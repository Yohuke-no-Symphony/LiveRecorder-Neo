using System.Net.Sockets;
using System.Security.Authentication;
using Yohuke.LiveRecorder.Agent.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Agent.Worker.Hosting;

internal static class AgentApplication
{
    internal static async Task RegisterAsync(string path, CancellationToken cancellationToken)
    {
        using var settings = new WorkerSettingsStore(path, "Agent");
        await settings.LoadAsync(cancellationToken);
        var connection = WorkerConnectionSetup.Configure(settings.Current.Worker, "Agent worker registration");
        await settings.SaveAsync(settings.Current with { Worker = connection }, cancellationToken);
        var welcome = await ReadAsync(connection, cancellationToken);
        if (string.IsNullOrWhiteSpace(welcome.Configuration.PythonWorkDirectory)
            && string.IsNullOrWhiteSpace(settings.Current.Configuration.PythonWorkDirectory))
        {
            await EditAsync(settings, welcome, cancellationToken);
        }
        await SynchronizeAsync(settings, welcome, cancellationToken);
        Console.WriteLine("Agent worker registered and settings synchronized: " + settings.Path);
    }

    internal static async Task ConfigureAsync(string path, CancellationToken cancellationToken, string? pythonWorkDirectory = null)
    {
        using var settings = new WorkerSettingsStore(path, "Agent");
        await settings.LoadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.Current.Worker.WorkerId) && string.IsNullOrWhiteSpace(settings.Current.Worker.Secret))
        {
            await settings.SaveAsync(settings.Current with { Configuration = Configuration(settings.Current.Configuration, pythonWorkDirectory) }, cancellationToken);
            Console.WriteLine("Local agent settings saved. Run 'register' to bind this worker.");
            return;
        }
        settings.Current.Worker.Validate();
        var welcome = await ReadAsync(settings.Current.Worker, cancellationToken);
        await EditAsync(settings, welcome, cancellationToken, pythonWorkDirectory);
        await SynchronizeAsync(settings, welcome, cancellationToken);
        Console.WriteLine("Agent settings synchronized: " + settings.Path);
    }

    internal static async Task RunAsync(string path, CancellationToken cancellationToken, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        using var settings = new WorkerSettingsStore(path, "Agent");
        await settings.LoadAsync(cancellationToken);
        settings.Current.Worker.Validate();
        var delay = 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var welcome = await ReadAsync(settings.Current.Worker, cancellationToken);
                await SynchronizeAsync(settings, welcome, cancellationToken);
                break;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is IOException or SocketException or AuthenticationException or OperationCanceledException)
            {
                log("Unable to synchronize agent settings (" + error.GetType().Name + "). Retrying.");
                await Task.Delay(TimeSpan.FromSeconds(delay), cancellationToken);
                delay = Math.Min(delay * 2, 30);
            }
        }
        await new AgentWorkerRuntime(settings, log).RunAsync(cancellationToken);
    }

    private static async Task SynchronizeAsync(WorkerSettingsStore settings, WorkerWelcome welcome, CancellationToken cancellationToken)
    {
        var update = WorkerSettingsSynchronization.CreateUpdate(settings.Current, welcome, "Agent");
        if (update is not null)
        {
            await using var connection = await WorkerControlClient.ConnectAsync(settings.Current.Worker, cancellationToken);
            welcome = await connection.ExchangeAsync<WorkerHello, WorkerWelcome>("Hello", "Welcome", update, cancellationToken);
        }
        await settings.SaveRemoteConfigurationAsync(welcome.Configuration, welcome.ConfigurationRevision, cancellationToken);
    }

    private static Task EditAsync(WorkerSettingsStore settings, WorkerWelcome welcome, CancellationToken cancellationToken, string? pythonWorkDirectory = null)
    {
        var draft = WorkerSettingsSynchronization.Accept(settings.Current, welcome.Configuration, welcome.ConfigurationRevision, "Agent")
            with { Configuration = Configuration(welcome.Configuration, pythonWorkDirectory) };
        return settings.SaveAsync(draft, cancellationToken);
    }

    private static WorkerConfiguration Configuration(WorkerConfiguration value, string? pythonWorkDirectory) =>
        pythonWorkDirectory is null ? AgentSetup.Configure(value) : value with { PythonWorkDirectory = pythonWorkDirectory };

    private static async Task<WorkerWelcome> ReadAsync(WorkerConnectionOptions options, CancellationToken cancellationToken)
    {
        await using var connection = await WorkerControlClient.ConnectAsync(options, cancellationToken);
        return await connection.ExchangeAsync<WorkerHello, WorkerWelcome>("Hello", "Welcome", new()
        {
            Kind = "Agent", WorkerId = options.WorkerId, Secret = options.Secret
        }, cancellationToken);
    }
}
