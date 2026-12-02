using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Services;

[SupportedOSPlatform("windows")]
internal static class WindowsServiceLogonPolicy
{
    private const uint POLICY_VIEW_LOCAL_INFORMATION = 0x0001;
    private const uint POLICY_CREATE_ACCOUNT = 0x0010;
    private const uint POLICY_LOOKUP_NAMES = 0x0800;
    private const uint STATUS_NO_MORE_ENTRIES = 0x8000001A;
    private const int ERROR_LOGON_TYPE_NOT_GRANTED = 1385;

    internal static void GrantIfAllowed(SecurityIdentifier account, IdentityReferenceCollection? groups)
    {
        var attributes = new WindowsLsaObjectAttributes();
        RequireSuccess(LsaOpenPolicy(IntPtr.Zero, in attributes,
            POLICY_LOOKUP_NAMES | POLICY_VIEW_LOCAL_INFORMATION | POLICY_CREATE_ACCOUNT, out var policy),
            "Unable to open the Windows service logon policy");
        try
        {
            var deny = new WindowsLsaUnicodeString("SeDenyServiceLogonRight");
            var deniedAccounts = ReadAccounts(policy, deny);
            var serviceGroup = new SecurityIdentifier(WellKnownSidType.ServiceSid, null);
            if (deniedAccounts.Contains(account) || deniedAccounts.Contains(serviceGroup)
                || groups is not null && groups.OfType<SecurityIdentifier>().Any(deniedAccounts.Contains))
            {
                throw WindowsWorkerServiceCredential.NativeFailure(
                    "Windows policy explicitly denies service logon for this account or one of its groups",
                    ERROR_LOGON_TYPE_NOT_GRANTED);
            }

            var allow = new WindowsLsaUnicodeString("SeServiceLogonRight");
            if (ReadAccounts(policy, allow).Contains(account))
            {
                return;
            }

            var sidBytes = new byte[account.BinaryLength];
            account.GetBinaryForm(sidBytes, 0);
            RequireSuccess(LsaAddAccountRights(policy, sidBytes, in allow, 1),
                "Unable to grant the Windows 'Log on as a service' right to the current account");
        }
        finally
        {
            LsaClose(policy);
        }
    }

    private static HashSet<SecurityIdentifier> ReadAccounts(IntPtr policy, WindowsLsaUnicodeString right)
    {
        var status = LsaEnumerateAccountsWithUserRight(policy, in right, out var buffer, out var count);
        HashSet<SecurityIdentifier> accounts = new();
        if (status == STATUS_NO_MORE_ENTRIES)
        {
            return accounts;
        }

        RequireSuccess(status, "Unable to read the Windows service logon policy");
        try
        {
            for (var index = 0; index < count; index++)
            {
                var sid = Marshal.ReadIntPtr(buffer, checked(index * IntPtr.Size));
                accounts.Add(new SecurityIdentifier(sid));
            }
            return accounts;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                LsaFreeMemory(buffer);
            }
        }
    }

    private static void RequireSuccess(uint status, string operation)
    {
        if (status != 0)
        {
            throw WindowsWorkerServiceCredential.NativeFailure(operation, unchecked((int)LsaNtStatusToWinError(status)));
        }
    }

    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(IntPtr systemName, in WindowsLsaObjectAttributes objectAttributes,
        uint desiredAccess, out IntPtr policyHandle);

    [DllImport("advapi32.dll")]
    private static extern uint LsaEnumerateAccountsWithUserRight(IntPtr policyHandle, in WindowsLsaUnicodeString userRight,
        out IntPtr buffer, out uint countReturned);

    [DllImport("advapi32.dll")]
    private static extern uint LsaAddAccountRights(IntPtr policyHandle, byte[] accountSid,
        in WindowsLsaUnicodeString userRights, uint countOfRights);

    [DllImport("advapi32.dll")]
    private static extern uint LsaNtStatusToWinError(uint status);

    [DllImport("advapi32.dll")]
    private static extern uint LsaFreeMemory(IntPtr buffer);

    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr policyHandle);
}
