using System.Globalization;
using Yohuke.DanmuCore.Apis;
using Yohuke.DanmuCore.Apis.Models.Bilibili;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AudienceMedalWallReader : IDisposable
{
    private readonly HttpClient? client;
    private readonly BilibiliApi api;

    internal AudienceMedalWallReader(HttpMessageHandler? handler = null)
    {
        client = handler is null ? null : new(handler);
        api = new(timeout: TimeSpan.FromSeconds(20), httpClient: client);
    }

    internal async Task<AudienceMedalWorkerResult> ReadAsync(string uid, AudienceMedalCredentials credentials, CancellationToken ct)
    {
        if (!long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var targetUid) || targetUid <= 0 ||
            targetUid.ToString(CultureInfo.InvariantCulture) != uid)
        {
            throw new InvalidDataException("The coordinator returned an invalid audience UID.");
        }

        long? accountUid = long.TryParse(credentials.AccountUid, NumberStyles.None, CultureInfo.InvariantCulture, out var account) &&
            account > 0 && account.ToString(CultureInfo.InvariantCulture) == credentials.AccountUid ? account : null;
        var result = await api.GetAudienceMedalWallAsync(targetUid, accountUid, credentials.Cookie, cancellationToken: ct);
        if (result.Status == BilibiliReadStatus.AuthenticationRequired)
        {
            return new("AccountUnavailable", []);
        }
        if (result.Status == BilibiliReadStatus.RateLimited && result.ApiCode != -429)
        {
            return new("RateLimited", [], RetryAfterSeconds: result.RetryAfter is { } retry
                ? (int)Math.Clamp(Math.Ceiling(retry.TotalSeconds), 0, int.MaxValue) : null);
        }
        if (result.Data is not { } wall)
        {
            var error = result switch
            {
                { Status: BilibiliReadStatus.RequestFailed } => "RequestFailed",
                { Status: BilibiliReadStatus.HttpError } => "HttpError",
                { InvalidField: "data.visibility" } => "VisibilityUnknown",
                { InvalidField: "data" } or { ApiCode: not (null or 0) } => "ApiError",
                _ => "InvalidResponse"
            };
            return new("Failed", [], error);
        }

        var badges = wall.Medals.Select(medal => new AudienceMedalWorkerBadge(
            medal.StreamerUid.ToString(CultureInfo.InvariantCulture), medal.StreamerName, medal.Name, medal.Level, medal.IsWearing))
            .ToArray();
        var status = wall switch
        {
            { IsHidden: true } => "Hidden",
            { IsWornOnly: true } => "WornOnly",
            { IsPartial: true } => "Partial",
            _ => "Complete"
        };
        return new(status, badges);
    }

    public void Dispose()
    {
        api.Dispose();
        client?.Dispose();
    }
}
