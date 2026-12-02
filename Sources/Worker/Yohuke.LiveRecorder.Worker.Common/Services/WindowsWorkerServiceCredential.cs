using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Services;

[SupportedOSPlatform("windows")]
internal sealed class WindowsWorkerServiceCredential : IDisposable
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
    private const uint SERVICE_CHANGE_CONFIG = 0x0002;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x0010;
    private const uint SERVICE_DEMAND_START = 0x0003;
    private const uint SERVICE_ERROR_NORMAL = 0x0001;
    private const uint SERVICE_NO_CHANGE = uint.MaxValue;
    private const uint LOGON32_LOGON_SERVICE = 5;
    private const uint LOGON32_PROVIDER_DEFAULT = 0;
    private const int ERROR_LOGON_TYPE_NOT_GRANTED = 1385;

    private readonly SecurityIdentifier accountSid;
    private readonly IdentityReferenceCollection? groups;
    private readonly SecureString password;
    private readonly CancellationToken cancellationToken;

    internal string Name { get; }

    private WindowsWorkerServiceCredential(string name, SecurityIdentifier accountSid, IdentityReferenceCollection? groups,
        SecureString password, CancellationToken cancellationToken)
    {
        Name = name;
        this.accountSid = accountSid;
        this.groups = groups;
        this.password = password;
        this.cancellationToken = cancellationToken;
    }

    internal static WindowsWorkerServiceCredential ReadCurrent(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Console.IsInputRedirected)
        {
            throw new WorkerServiceException("Install from an interactive terminal to enter your Windows password, or use 'install --virtual-account'.");
        }

        using var identity = WindowsIdentity.GetCurrent();
        var accountSid = identity.User ?? throw new WorkerServiceException("Unable to determine the current Windows account.");
        var name = identity.Name;
        var groups = identity.Groups;
        var password = ReadPassword(name, cancellationToken);
        return new(name, accountSid, groups, password, cancellationToken);
    }

    internal void CreateService(string serviceName, string displayName, string imagePath)
    {
        using var manager = OpenSCManager(null, null, SC_MANAGER_CREATE_SERVICE);
        if (manager.IsInvalid)
        {
            throw NativeFailure("Unable to open the Windows Service Control Manager", Marshal.GetLastPInvokeError());
        }

        ValidateServiceLogon();
        cancellationToken.ThrowIfCancellationRequested();
        var passwordPointer = Marshal.SecureStringToGlobalAllocUnicode(password);
        try
        {
            using var service = CreateServiceNative(manager, serviceName, displayName, SERVICE_QUERY_STATUS,
                SERVICE_WIN32_OWN_PROCESS, SERVICE_DEMAND_START, SERVICE_ERROR_NORMAL, imagePath, null, IntPtr.Zero,
                null, Name, passwordPointer);
            if (service.IsInvalid)
            {
                throw NativeFailure("Unable to install the Windows worker service", Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
        }
    }

    internal void ChangeServiceAccount(string serviceName)
    {
        using var manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (manager.IsInvalid)
        {
            throw NativeFailure("Unable to open the Windows Service Control Manager", Marshal.GetLastPInvokeError());
        }

        using var service = OpenService(manager, serviceName, SERVICE_CHANGE_CONFIG);
        if (service.IsInvalid)
        {
            throw NativeFailure("Unable to open the Windows worker service", Marshal.GetLastPInvokeError());
        }

        ValidateServiceLogon();
        cancellationToken.ThrowIfCancellationRequested();
        var passwordPointer = Marshal.SecureStringToGlobalAllocUnicode(password);
        try
        {
            if (!ChangeServiceConfig(service, SERVICE_NO_CHANGE, SERVICE_NO_CHANGE, SERVICE_NO_CHANGE, null, null,
                    IntPtr.Zero, null, Name, passwordPointer, null))
            {
                throw NativeFailure("Unable to update the Windows worker service account", Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
        }
    }

    private static SecureString ReadPassword(string name, CancellationToken cancellationToken)
    {
        var password = new SecureString();
        try
        {
            Console.Error.Write($"Enter the Windows password for {name} (input hidden) ");
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Console.KeyAvailable)
                {
                    cancellationToken.WaitHandle.WaitOne(50);
                    continue;
                }

                var input = Console.ReadKey(intercept: true);
                if (input.Key == ConsoleKey.Enter)
                {
                    Console.Error.WriteLine();
                    password.MakeReadOnly();
                    return password;
                }

                if (input.Key == ConsoleKey.Backspace && password.Length > 0)
                {
                    password.RemoveAt(password.Length - 1);
                }
                else if (!char.IsControl(input.KeyChar))
                {
                    password.AppendChar(input.KeyChar);
                }
            }
        }
        catch
        {
            password.Dispose();
            throw;
        }
    }

    private void ValidateServiceLogon()
    {
        cancellationToken.ThrowIfCancellationRequested();
        var separator = Name.IndexOf('\\');
        var userName = separator < 0 ? Name : Name[(separator + 1)..];
        var domain = separator < 0 ? Name.Contains('@') ? null : "." : Name[..separator];
        var error = TryServiceLogon(userName, domain);
        if (error == ERROR_LOGON_TYPE_NOT_GRANTED)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WindowsServiceLogonPolicy.GrantIfAllowed(accountSid, groups);
            error = TryServiceLogon(userName, domain);
        }

        if (error != 0)
        {
            var operation = error == ERROR_LOGON_TYPE_NOT_GRANTED
                ? "Windows did not allow this account to log on as a service. Check the effective service logon policy"
                : "Unable to log on as a Windows service using the current account and supplied password";
            throw NativeFailure(operation, error);
        }
    }

    private int TryServiceLogon(string userName, string? domain)
    {
        var passwordPointer = Marshal.SecureStringToGlobalAllocUnicode(password);
        try
        {
            var loggedOn = LogonUser(userName, domain, passwordPointer, LOGON32_LOGON_SERVICE, LOGON32_PROVIDER_DEFAULT, out var token);
            var error = loggedOn ? 0 : Marshal.GetLastPInvokeError();
            token.Dispose();
            return error;
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
        }
    }

    internal static WorkerServiceException NativeFailure(string operation, int error)
    {
        var native = new Win32Exception(error);
        var failure = new WorkerServiceException($"{operation} (Windows error {error}). {native.Message}", native);
        failure.Data["NativeErrorCode"] = error;
        failure.Data["NativeMessage"] = native.Message;
        return failure;
    }

    /// <inheritdoc />
    public void Dispose() => password.Dispose();

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern WindowsServiceHandle OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern WindowsServiceHandle OpenService(WindowsServiceHandle manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern WindowsServiceHandle CreateServiceNative(WindowsServiceHandle manager, string serviceName,
        string displayName, uint desiredAccess, uint serviceType, uint startType, uint errorControl, string binaryPath,
        string? loadOrderGroup, IntPtr tagId, string? dependencies, string accountName, IntPtr password);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig(WindowsServiceHandle service, uint serviceType, uint startType,
        uint errorControl, string? binaryPath, string? loadOrderGroup, IntPtr tagId, string? dependencies,
        string accountName, IntPtr password, string? displayName);

    [DllImport("advapi32.dll", EntryPoint = "LogonUserW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUser(string userName, string? domain, IntPtr password, uint logonType, uint logonProvider,
        out SafeAccessTokenHandle token);
}
