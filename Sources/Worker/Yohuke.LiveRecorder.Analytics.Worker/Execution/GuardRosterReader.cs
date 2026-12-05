using System.Globalization;
using Yohuke.DanmuCore.Apis;
using Yohuke.DanmuCore.Apis.Models.Bilibili;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class GuardRosterReader : IDisposable
{
    private readonly PlatformCollectionRateHandler requests;
    private readonly HttpClient client;
    private readonly BilibiliApi api;

    internal GuardRosterReader(HttpMessageHandler? handler = null, PlatformCollectionRequestGate? requestGate = null)
    {
        requests = new(handler, requestGate);
        client = new(requests) { Timeout = Timeout.InfiniteTimeSpan };
        api = new(timeout: TimeSpan.FromSeconds(20), httpClient: client);
    }

    internal async Task<GuardRosterPage> ReadAsync(GuardRosterAssignment assignment, CancellationToken ct)
    {
        if (assignment.RoomId <= 0 || assignment.Page is < 1 or > GuardRosterAssignment.MAX_PAGES ||
            !long.TryParse(assignment.StreamerUid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
            uid.ToString(CultureInfo.InvariantCulture) != assignment.StreamerUid)
        {
            throw new InvalidDataException("The coordinator returned an invalid guard roster assignment.");
        }

        requests.Configure(assignment.RequestIntervalSeconds, assignment.LeaseUntilUtc,
            assignment.RequiresRequestPermit ? assignment.LeaseToken : null);
        var result = await api.GetGuardRosterAsync(assignment.RoomId, uid, assignment.Page, GuardRosterAssignment.PAGE_SIZE,
            cancellationToken: ct);
        if (result.Status == BilibiliReadStatus.RateLimited)
        {
            return new("RateLimited", assignment.Page, null, null, [],
                RetryAfterSeconds: PlatformCollectionRateHandler.RetryAfterSeconds(result.RetryAfter));
        }
        if (result.HttpStatus is { } status && (int)status is < 200 or >= 300)
        {
            return new("Failed", assignment.Page, null, null, [], "HttpError");
        }
        if (result.Data is not { } page || page.TotalPages > GuardRosterAssignment.MAX_PAGES ||
            page.TotalCount > GuardRosterAssignment.MAX_PAGES * GuardRosterAssignment.PAGE_SIZE + 3 ||
            page.Members.Any(member => member.UserName.Length > GuardRosterPage.MAX_NAME_LENGTH))
        {
            return new("Failed", assignment.Page, null, null, [],
                result.Status == BilibiliReadStatus.RequestFailed ? "RequestFailed" : "InvalidResponse");
        }

        return new("Complete", assignment.Page, page.TotalPages, (int)page.TotalCount,
            page.Members.Select(member => new GuardRosterMember(member.Uid.ToString(CultureInfo.InvariantCulture), member.UserName,
                member.GuardLevel, member.AccompanyDays, member.Rank, member.AvatarUrl)).ToArray());
    }

    public void Dispose()
    {
        api.Dispose();
        client.Dispose();
    }
}
