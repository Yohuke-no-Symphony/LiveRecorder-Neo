using System.Globalization;
using Yohuke.DanmuCore.Apis;
using Yohuke.DanmuCore.Apis.Models.Bilibili;
using Yohuke.LiveRecorder.Analytics.Contracts;
using static Yohuke.LiveRecorder.Analytics.Contracts.PlatformCollectionAssignment;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionReader : IDisposable
{
    private readonly PlatformCollectionRateHandler requests;
    private readonly HttpClient client;
    private readonly BilibiliApi api;
    private readonly SemaphoreSlim readGate = new(1, 1);

    internal PlatformCollectionReader(HttpMessageHandler? handler = null, PlatformCollectionRequestGate? requestGate = null)
    {
        requests = new(handler, requestGate, paceInSerial: true);
        client = new(requests) { Timeout = Timeout.InfiniteTimeSpan };
        api = new(timeout: Timeout.InfiniteTimeSpan, httpClient: client);
    }

    internal async Task<PlatformCollectionResult> ReadAsync(PlatformCollectionAssignment assignment,
        AudienceMedalCredentials? credentials, CancellationToken ct, Action<string>? log = null)
    {
        var uid = Validate(assignment);
        await readGate.WaitAsync(ct);
        try
        {
            requests.Configure(assignment.RequestIntervalSeconds, assignment.LeaseUntilUtc,
                assignment.RequiresRequestPermit ? assignment.LeaseToken : null);
            return await ReadCoreAsync(assignment, uid, credentials?.Cookie, ct, log);
        }
        finally
        {
            readGate.Release();
        }
    }

    private async Task<PlatformCollectionResult> ReadCoreAsync(PlatformCollectionAssignment assignment, long uid,
        string? cookie, CancellationToken ct, Action<string>? log)
    {
        var started = DateTime.UtcNow;
        if (assignment.Kind is VIDEO_DIRECTORY or VIDEO_COMMENTS or VIDEO_REPLIES &&
            (string.IsNullOrWhiteSpace(cookie) || cookie.Contains('\r') || cookie.Contains('\n')))
        {
            return new("Failed", assignment.Kind, started, Error: "AccountUnavailable");
        }

        try
        {
            return assignment.Kind switch
            {
                FOLLOWERS => Finish(await api.GetFollowerCountAsync(uid, cancellationToken: ct),
                    (value, observed) => new("Complete", assignment.Kind, observed, FollowerCount: value.Count), assignment, started, log),
                VIDEO_DIRECTORY => Finish(await api.GetVideoSubmissionsAsync(uid, assignment.Page, assignment.PageSize, cookie!, cancellationToken: ct),
                    (value, observed) => Directory(value, assignment.Kind, observed), assignment, started, log),
                VIDEO_STATISTICS => Finish(await api.GetVideoDetailsAsync(assignment.Bvid!, uid, cancellationToken: ct),
                    (value, observed) => Video(value, assignment, uid, observed), assignment, started, log),
                VIDEO_COMMENTS => Finish(await api.GetVideoCommentsAsync(assignment.Bvid!, ParseId(assignment.Aid!), assignment.Page,
                        assignment.PageSize, assignment.CommentCursor, cookie!, cancellationToken: ct),
                    (value, observed) => Comments(value, assignment.Kind, observed), assignment, started, log),
                VIDEO_REPLIES => Finish(await api.GetVideoRepliesAsync(assignment.Bvid!, ParseId(assignment.Aid!),
                        ParseId(assignment.RootRpid!), assignment.Page, assignment.PageSize, cookie!, cancellationToken: ct),
                    (value, observed) => Comments(value, assignment.Kind, observed), assignment, started, log),
                _ => throw new InvalidDataException("Unsupported platform collection kind.")
            };
        }
        catch (TimeoutException)
        {
            return new("Failed", assignment.Kind, started, Error: "RequestIntervalExceedsLease");
        }
    }

    private PlatformCollectionResult Finish<T>(BilibiliReadResult<T> read, Func<T, DateTime, PlatformCollectionResult> map,
        PlatformCollectionAssignment assignment, DateTime started, Action<string>? log) where T : class
    {
        var observed = read.DuringWbiSigning ? started : read.ResponseReceivedAtUtc?.UtcDateTime ?? started;
        var kind = assignment.Kind;
        if (kind == VIDEO_REPLIES && read.Status == BilibiliReadStatus.IncompletePage && read.Data is BilibiliCommentPage partialPage)
        {
            log?.Invoke(FormattableString.Invariant($"Platform collection ({kind}): skipped replies (bvid={assignment.Bvid}, rootRpid={assignment.RootRpid}, page={partialPage.Page}, pageSize={partialPage.PageSize}, {read.InvalidDetail})."));
            return assignment.AcceptsPartialReplyPages
                ? Comments(partialPage, kind, observed, hasSkippedReplies: true)
                : new("Unavailable", kind, observed, Error: "VisibilityUnavailable");
        }
        var result = read.Data is { } data && read.Status is BilibiliReadStatus.Success or BilibiliReadStatus.IncompletePage
            ? map(data, observed)
            : Failure(read, kind, observed);
        var stage = read.DuringWbiSigning ? "WBI signing keys" : "data response";
        if (read.HttpStatus is { } httpStatus && (int)httpStatus is < 200 or >= 300)
        {
            log?.Invoke($"Platform collection ({kind}, {stage}): HTTP {(int)httpStatus}.");
        }
        else if (result.Status != "Complete" && result.Error != "RequestFailed")
        {
            var code = read.ApiCode?.ToString(CultureInfo.InvariantCulture) ?? "missing";
            var field = read.InvalidField != null && (kind == VIDEO_DIRECTORY || kind is VIDEO_COMMENTS or VIDEO_REPLIES && read.InvalidField != "data")
                ? $" (field: {read.InvalidField})" : "";
            var replyContext = "";
            if (kind == VIDEO_REPLIES && result.Error == "InvalidResponse")
            {
                var detail = read.InvalidDetail is { } invalidDetail ? $", {invalidDetail}" : "";
                replyContext = FormattableString.Invariant($" (bvid={assignment.Bvid}, rootRpid={assignment.RootRpid}, page={assignment.Page}, pageSize={assignment.PageSize}{detail})");
            }
            log?.Invoke($"Platform collection ({kind}, {stage}): API code {code}, {result.Error}{field}{replyContext}.");
        }

        return result;
    }

    private static PlatformCollectionResult Failure<T>(BilibiliReadResult<T> read, string kind, DateTime observed) => read switch
    {
        { Status: BilibiliReadStatus.RateLimited } => new("RateLimited", kind, observed, Error: "PlatformCooldown",
            RetryAfterSeconds: PlatformCollectionRateHandler.RetryAfterSeconds(read.RetryAfter)),
        { Status: BilibiliReadStatus.VideoUnavailable } => new("Unavailable", kind, observed, Error: "VideoUnavailable"),
        { Status: BilibiliReadStatus.VisibilityUnavailable } => new("Unavailable", kind, observed, Error: "VisibilityUnavailable"),
        { Status: BilibiliReadStatus.CommentsClosed } => new("Unavailable", kind, observed, Error: "CommentsClosed"),
        { Status: BilibiliReadStatus.RequestFailed } => new("Failed", kind, observed, Error: "RequestFailed"),
        { HttpStatus: { } status } when (int)status is < 200 or >= 300 =>
            new("Failed", kind, observed, Error: read.DuringWbiSigning ? "RequestFailed" : "HttpError"),
        { Status: BilibiliReadStatus.AuthenticationRequired, ApiCode: -101 } =>
            new("Failed", kind, observed, Error: kind == VIDEO_DIRECTORY ? "AccountUnavailable" : "AuthenticationRequired"),
        { Status: BilibiliReadStatus.ApiError } or { Status: BilibiliReadStatus.AuthenticationRequired, ApiCode: -111 } =>
            new("Failed", kind, observed, Error: "ApiError"),
        { Status: BilibiliReadStatus.IncompletePage } => new("Failed", kind, observed, Error: "IncompleteDirectory"),
        { InvalidField: "data.replies.item.content.message" } => new("Failed", kind, observed, Error: "CommentTooLong"),
        _ => new("Failed", kind, observed, Error: "InvalidResponse")
    };

    private static PlatformCollectionResult Directory(BilibiliVideoSubmissionPage data, string kind, DateTime observed)
    {
        var priorPagesSize = (data.Page - 1L) * data.PageSize;
        if (data.TotalCount == 0 && data.Videos.Count != 0 || data.Videos.Count == 0 && priorPagesSize < data.TotalCount)
        {
            return new("Failed", kind, observed, Error: "IncompleteDirectory");
        }

        var uid = data.Uid.ToString(CultureInfo.InvariantCulture);
        var items = data.Videos.Select(video => new PlatformVideoDirectoryItem(video.Bvid,
            video.Aid.ToString(CultureInfo.InvariantCulture), uid, video.Title, video.PublishedAtUtc.UtcDateTime,
            video.CoverUrl, video.DurationSeconds)).ToArray();
        return new("Complete", kind, observed, Directory: new(data.Page, data.PageSize, data.TotalCount, items));
    }

    private static PlatformCollectionResult Video(BilibiliVideoDetails data, PlatformCollectionAssignment assignment, long uid, DateTime observed)
    {
        if (data.AuthorUid != uid && !data.CollaboratorUids.Contains(uid) || data.ViewCount is null && data.LikeCount is null &&
            data.CoinCount is null && data.FavoriteCount is null && data.CommentCount is null)
        {
            return new("Failed", assignment.Kind, observed, Error: "InvalidResponse");
        }

        return new("Complete", assignment.Kind, observed, Video: new(data.Bvid, data.Aid.ToString(CultureInfo.InvariantCulture),
            assignment.StreamerUid, data.ViewCount, data.LikeCount, data.CoinCount, data.FavoriteCount, data.CommentCount));
    }

    private static PlatformCollectionResult Comments(BilibiliCommentPage data, string kind, DateTime observed, bool hasSkippedReplies = false)
    {
        var items = data.Items.Select(item => new PlatformCommentItem(item.Rpid.ToString(CultureInfo.InvariantCulture),
            item.Uid.ToString(CultureInfo.InvariantCulture), item.Name, item.Text, item.PublishedAtUtc.UtcDateTime,
            item.RootRpid?.ToString(CultureInfo.InvariantCulture), item.ParentRpid?.ToString(CultureInfo.InvariantCulture),
            item.Likes, item.ReplyCount, item.Emoticons?.Select(image => new PlatformCommentEmoticon(image.Text, image.Url)).ToArray())).ToArray();
        return new("Complete", kind, observed, Comments: new(data.Aid.ToString(CultureInfo.InvariantCulture),
            data.RootRpid?.ToString(CultureInfo.InvariantCulture), data.Page, data.PageSize, data.HasMore, items, data.NextCursor)
            { HasSkippedReplies = hasSkippedReplies });
    }

    private static long Validate(PlatformCollectionAssignment assignment)
    {
        if (!TryReadId(assignment.StreamerUid, out var uid) || assignment.Page < 1 ||
            assignment.PageSize is < 1 or > MAX_PAGE_SIZE ||
            !double.IsFinite(assignment.RequestIntervalSeconds) || assignment.RequestIntervalSeconds is < 0.1 or > 86400 ||
            assignment.Kind is not (FOLLOWERS or VIDEO_DIRECTORY or VIDEO_STATISTICS or VIDEO_COMMENTS or VIDEO_REPLIES) ||
            assignment.Kind is VIDEO_COMMENTS or VIDEO_REPLIES && !ValidCommentAssignment(assignment) ||
            assignment.Kind == VIDEO_STATISTICS && !IsBvid(assignment.Bvid))
        {
            throw new InvalidDataException("The coordinator returned an invalid platform collection assignment.");
        }

        return uid;
    }

    private static bool ValidCommentAssignment(PlatformCollectionAssignment assignment)
    {
        if (!IsBvid(assignment.Bvid) || !TryReadId(assignment.Aid, out _))
        {
            return false;
        }

        if (assignment.Kind == VIDEO_REPLIES)
        {
            return TryReadId(assignment.RootRpid, out _) && assignment.CommentCursor is null && assignment.PageSize == COMMENT_PAGE_SIZE;
        }

        return assignment.RootRpid is null && assignment.PageSize == COMMENT_ROOT_PAGE_SIZE &&
            (assignment.Page == 1 ? assignment.CommentCursor is null : BilibiliCommentPage.IsValidCursor(assignment.CommentCursor));
    }

    private static bool IsBvid(string? value) => value is { Length: 12 } && value.StartsWith("BV", StringComparison.Ordinal) &&
        value.All(char.IsAsciiLetterOrDigit);

    private static bool TryReadId(string? value, out long id) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == value;

    private static long ParseId(string value) => long.Parse(value, CultureInfo.InvariantCulture);

    public void Dispose()
    {
        api.Dispose();
        client.Dispose();
        readGate.Dispose();
    }
}
