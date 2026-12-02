using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Bilibili;

public sealed partial class BilibiliService
{
    internal async Task<string?> SelectMedalAccountAsync(string? preferred, CancellationToken ct)
    {
        if (preferred is not null)
        {
            return preferred;
        }
        var accounts = await ReadAccountsAsync(ct);
        var configured = (await settingsStore.GetAsync(ct)).DefaultBilibiliAccountId;
        var account = SelectDefaultAccount(accounts, configured);
        return account?.Status == "Valid" ? account.Id : null;
    }

    internal async Task<bool> IsMedalAccountValidAsync(string id, CancellationToken ct) =>
        (await ReadCurrentAccountAsync(id, ct))?.Status == "Valid";

    internal async Task<(AudienceMedalCredentials Credentials, string Version)?> ReadMedalCredentialsAsync(
        string accountId, CancellationToken ct)
    {
        var account = await ReadCurrentAccountAsync(accountId, ct);
        if (account?.Status != "Valid")
        {
            return null;
        }
        try
        {
            var credentials = ReadRecordingCredentials(account);
            var uid = account.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return (new AudienceMedalCredentials(uid, credentials.Cookie), TranscodeWorkerService.SecretHash(account.ProtectedCredentials));
        }
        catch (InfrastructureException)
        {
            await SaveValidationAsync(account, "Unavailable", ct);
            return null;
        }
    }

    internal async Task ExpireMedalAccountAsync(string id, string version, CancellationToken ct)
    {
        var account = await ReadCurrentAccountAsync(id, ct);
        if (account is not null && TranscodeWorkerService.SecretHash(account.ProtectedCredentials) == version)
        {
            await SaveValidationAsync(account, "Expired", ct);
        }
    }
}
