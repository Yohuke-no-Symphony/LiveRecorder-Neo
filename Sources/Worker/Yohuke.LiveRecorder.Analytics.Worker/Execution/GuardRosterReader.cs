using System.Globalization;
using Yohuke.DanmuCore.Apis;
using Yohuke.DanmuCore.Apis.Models.Bilibili;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class GuardRosterReader : IDisposable
{
    private readonly HttpClient? client;
    private readonly BilibiliApi api;

    internal GuardRosterReader(HttpMessageHandler? handler = null)
    {
        client = handler is null ? null : new(handler);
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

        var result = await api.GetGuardRosterAsync(assignment.RoomId, uid, assignment.Page, GuardRosterAssignment.PAGE_SIZE,
            cancellationToken: ct);
        if (result.Status == BilibiliReadStatus.RateLimited)
        {
            return new("RateLimited", assignment.Page, null, null, [],
                RetryAfterSeconds: result.RetryAfter is { } retry ? (int)Math.Clamp(Math.Ceiling(retry.TotalSeconds), 0, 86400) : null);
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
        client?.Dispose();
    }
}
