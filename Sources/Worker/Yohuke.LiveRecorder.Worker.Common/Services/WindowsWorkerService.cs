using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Microsoft.Win32;
using Yohuke.LiveRecorder.Transcoding.Worker.CommandLine;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Services;

[SupportedOSPlatform("windows")]
internal sealed class WindowsWorkerService(WorkerServiceIdentity identity)
{
    private WorkerServiceFiles Files { get; } = new(identity);

    private string ServiceControllerPath => Path.Combine(Environment.SystemDirectory, "sc.exe");

    internal async Task ExecuteAsync(WorkerCommand command, string configurationPath, CancellationToken cancellationToken,
        bool useVirtualAccount)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (command)
        {
            case WorkerCommand.Install:
                await InstallAsync(configurationPath, useVirtualAccount, cancellationToken);
                break;
            case WorkerCommand.Uninstall:
                await UninstallAsync(cancellationToken);
                break;
            case WorkerCommand.Start:
            case WorkerCommand.Stop:
                RequireOwnedService();
                await ChangeRunningStateAsync(command, cancellationToken);
                break;
            case WorkerCommand.Enable:
            case WorkerCommand.Disable:
                RequireOwnedService();
                await WorkerServiceProcess.ExecuteAsync(ServiceControllerPath,
                    ["config", identity.ServiceName, "start=", command == WorkerCommand.Enable ? "auto" : "demand"],
                    "change worker service startup", cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    private async Task InstallAsync(string configurationPath, bool useVirtualAccount, CancellationToken cancellationToken)
    {
        var invocation = WorkerServiceInvocation.Current(configurationPath);
        var imagePath = invocation.WindowsCommandLine();
        var isAgent = identity == WorkerServiceIdentity.Agent;
        var virtualAccount = @"NT SERVICE\" + identity.ServiceName;
        if (isAgent && !File.Exists(invocation.Arguments[^1]))
        {
            throw new WorkerServiceException("Register the Agent and save its settings before installing the service.");
        }
        var existing = ReadRegistration();
        if (existing is { } registration)
        {
            if (!MatchesInvocation(registration, imagePath)
                || !string.IsNullOrEmpty(registration.Description) && registration.Description != identity.OwnerMarker)
            {
                throw new WorkerServiceException("A service with this name is already installed with a different executable, configuration, or owner. Uninstall it before installing this worker.");
            }
            try
            {
                using var service = new ServiceController(identity.ServiceName);
                if (service.Status != ServiceControllerStatus.Stopped && isAgent)
                {
                    throw new WorkerServiceException("Stop the Agent service before running 'install' again.");
                }
            }
            catch (Exception exception) when (NativeError(exception) is 1060 or 1072)
            {
                var nativeError = NativeError(exception);
                var failure = new WorkerServiceException(nativeError == 1072
                    ? "The worker service is marked for deletion. Close open service management windows, then retry 'uninstall' or 'install'."
                    : "Windows still has a worker service registration whose service no longer exists. Wait for service removal to finish, then retry 'install'.", exception);
                failure.Data["NativeErrorCode"] = nativeError;
                failure.Data["NativeMessage"] = exception.Message;
                throw failure;
            }
            if (registration.Description != identity.OwnerMarker)
            {
                await SetDescriptionAsync(cancellationToken);
            }
            await ApplyRecoveryAsync(cancellationToken);
            if (isAgent)
            {
                RegisterEventSource();
                if (useVirtualAccount)
                {
                    await AgentServiceAccount.GrantWindowsAsync(invocation, virtualAccount, cancellationToken);
                    await WorkerServiceProcess.ExecuteAsync(ServiceControllerPath, ["config", identity.ServiceName, "obj=", virtualAccount],
                        "bind the Agent service to its virtual account", cancellationToken);
                }
                else
                {
                    await AgentServiceAccount.ValidateWindowsAsync(invocation.Arguments[^1], cancellationToken);
                    using var credential = WindowsWorkerServiceCredential.ReadCurrent(cancellationToken);
                    credential.ChangeServiceAccount(identity.ServiceName);
                }
            }
            return;
        }

        var created = false;
        var creationInProgress = false;
        try
        {
            if (isAgent && !useVirtualAccount)
            {
                await AgentServiceAccount.ValidateWindowsAsync(invocation.Arguments[^1], cancellationToken);
                using var credential = WindowsWorkerServiceCredential.ReadCurrent(cancellationToken);
                credential.CreateService(identity.ServiceName, identity.DisplayName, imagePath);
                created = true;
            }
            else
            {
                creationInProgress = true;
                var result = await WorkerServiceProcess.RunAsync(ServiceControllerPath,
                    ["create", identity.ServiceName, "binPath=", imagePath, "type=", "own", "start=", "demand",
                        "obj=", isAgent ? virtualAccount : "LocalSystem", "DisplayName=", identity.DisplayName], cancellationToken);
                creationInProgress = false;
                WorkerServiceProcess.RequireSuccess(result, "install the worker service");
                created = true;
            }
            await SetDescriptionAsync(cancellationToken);
            if (isAgent)
            {
                RegisterEventSource();
                if (useVirtualAccount)
                {
                    await AgentServiceAccount.GrantWindowsAsync(invocation, virtualAccount, cancellationToken);
                }
            }
            await ApplyRecoveryAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            if (created || creationInProgress)
            {
                try
                {
                    var current = ReadRegistration();
                    if (current is { } candidate && MatchesInvocation(candidate, imagePath)
                        && (string.IsNullOrEmpty(candidate.Description) || candidate.Description == identity.OwnerMarker))
                    {
                        await ChangeRunningStateAsync(WorkerCommand.Stop, CancellationToken.None);
                        await DeleteAsync(CancellationToken.None);
                    }
                }
                catch (Exception rollbackException)
                {
                    exception.Data["RollbackError"] = rollbackException.Message;
                }
            }
            throw;
        }
    }

    private void RegisterEventSource()
    {
        if (!EventLog.SourceExists(identity.ServiceName))
        {
            EventLog.CreateEventSource(identity.ServiceName, "Application");
        }
    }

    private Task SetDescriptionAsync(CancellationToken cancellationToken) =>
        WorkerServiceProcess.ExecuteAsync(ServiceControllerPath,
            ["description", identity.ServiceName, identity.OwnerMarker],
            "set worker service ownership", cancellationToken);

    private Task ApplyRecoveryAsync(CancellationToken cancellationToken) =>
        new WindowsWorkerRecoveryPolicy(identity.ServiceName).ApplyAsync(arguments =>
            WorkerServiceProcess.ExecuteAsync(ServiceControllerPath, arguments, "configure worker crash recovery", cancellationToken));

    private async Task UninstallAsync(CancellationToken cancellationToken)
    {
        if (ReadRegistration() is null)
        {
            return;
        }
        RequireOwnedService();
        try
        {
            await ChangeRunningStateAsync(WorkerCommand.Stop, cancellationToken);
        }
        catch (InvalidOperationException exception) when (NativeError(exception) is 1060 or 1072)
        {
        }
        await DeleteAsync(cancellationToken);
    }

    private async Task DeleteAsync(CancellationToken cancellationToken)
    {
        var result = await WorkerServiceProcess.RunAsync(ServiceControllerPath,
            ["delete", identity.ServiceName], cancellationToken);
        if (result.ExitCode is not (0 or 1060 or 1072))
        {
            WorkerServiceProcess.RequireSuccess(result, "remove the worker service");
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        try
        {
            while (ReadRegistration() is not null)
            {
                await Task.Delay(200, timeout.Token);
            }
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WorkerServiceException("Timed out waiting for the worker service to be removed. Close open service management windows and retry 'uninstall'.", exception);
        }
    }

    private async Task ChangeRunningStateAsync(WorkerCommand command, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(75));
        using var service = new ServiceController(identity.ServiceName);
        try
        {
            if (command == WorkerCommand.Start)
            {
                await StartAsync(service, timeout.Token);
            }
            else
            {
                await StopAsync(service, timeout.Token);
            }
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WorkerServiceException(command == WorkerCommand.Start
                ? "Timed out waiting for the worker service to start."
                : "Timed out waiting for the worker service to stop.", exception);
        }
    }

    private async Task StartAsync(ServiceController service, CancellationToken cancellationToken)
    {
        service.Refresh();
        if (service.Status == ServiceControllerStatus.StopPending)
        {
            await WaitForStatusAsync(service, ServiceControllerStatus.Stopped, cancellationToken);
        }
        if (service.Status == ServiceControllerStatus.Running)
        {
            return;
        }
        if (service.Status == ServiceControllerStatus.Stopped)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                service.Start();
            }
            catch (InvalidOperationException exception) when (NativeError(exception) == 1056)
            {
            }
            catch (InvalidOperationException exception) when (NativeError(exception) == 1069)
            {
                throw new WorkerServiceException("Windows could not log on the worker service account (error 1069). Check its service logon rights or run 'install' again with the current account password.", exception);
            }
        }
        else if (service.Status != ServiceControllerStatus.StartPending)
        {
            throw new WorkerServiceException("The worker service cannot start in its current state. Stop it before starting it again.");
        }
        await WaitForStatusAsync(service, ServiceControllerStatus.Running, cancellationToken);
    }

    private async Task StopAsync(ServiceController service, CancellationToken cancellationToken)
    {
        service.Refresh();
        while (service.Status is ServiceControllerStatus.StartPending or ServiceControllerStatus.ContinuePending or ServiceControllerStatus.PausePending)
        {
            await Task.Delay(200, cancellationToken);
            service.Refresh();
        }
        if (service.Status == ServiceControllerStatus.Stopped)
        {
            return;
        }
        if (service.Status != ServiceControllerStatus.StopPending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                service.Stop();
            }
            catch (InvalidOperationException exception) when (NativeError(exception) == 1062)
            {
            }
        }
        await WaitForStatusAsync(service, ServiceControllerStatus.Stopped, cancellationToken);
    }

    private async Task WaitForStatusAsync(ServiceController service, ServiceControllerStatus expected,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            service.Refresh();
            if (service.Status == expected)
            {
                return;
            }
            if (expected == ServiceControllerStatus.Running && service.Status == ServiceControllerStatus.Stopped)
            {
                throw new WorkerServiceException("The worker service stopped before becoming ready. Check its Windows event log.");
            }
            await Task.Delay(200, cancellationToken);
        }
    }

    internal void RequireOwnedService()
    {
        var registration = ReadRegistration()
            ?? throw new WorkerServiceException("The worker service is not installed. Run 'install' first.");
        if (registration.Description != identity.OwnerMarker || registration.DisplayName != identity.DisplayName)
        {
            throw new WorkerServiceException("A service with this name belongs to another installation.");
        }
    }

    private bool MatchesInvocation((string? ImagePath, string? Description, string? DisplayName) registration, string imagePath) =>
        string.Equals(registration.ImagePath, imagePath, StringComparison.OrdinalIgnoreCase) && registration.DisplayName == identity.DisplayName;

    private (string? ImagePath, string? Description, string? DisplayName)? ReadRegistration()
    {
        using var key = Registry.LocalMachine.OpenSubKey(identity.WindowsRegistryPath);
        if (key is null)
        {
            return null;
        }
        return (key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
            key.GetValue("Description", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
            key.GetValue("DisplayName", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
    }

    private int? NativeError(Exception exception) =>
        (exception as Win32Exception ?? exception.InnerException as Win32Exception)?.NativeErrorCode;
}
