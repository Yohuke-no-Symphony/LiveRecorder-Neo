namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>分析节点的一次主站公开指标采集租约；目录凭据通过独立接口按需取得。</summary>
public sealed record PlatformCollectionAssignment(string JobId, string Kind, string StreamerUid, string LeaseToken,
    DateTime LeaseUntilUtc, double RequestIntervalSeconds, int Page = 1, int PageSize = 30, string? Bvid = null,
    string? Aid = null, string? RootRpid = null, string? DirectoryJobId = null, string? CommentCursor = null, bool AcceptsPageProgress = false,
    bool RequiresRequestPermit = false)
{
    public const int EXECUTION_VERSION = 1;
    public const int PARALLEL_EXECUTION_VERSION = 1;
    public const string FOLLOWERS = "Followers";
    public const string VIDEO_DIRECTORY = "VideoDirectory";
    public const string VIDEO_DIRECTORY_STAGE = "CollectingVideoDirectory";
    public const string VIDEO_STATISTICS = "VideoStatistics";
    public const string VIDEO_COMMENTS = "VideoComments";
    public const string VIDEO_REPLIES = "VideoReplies";
    public const int COMMENT_EXECUTION_VERSION = 1;
    public const int COMMENT_PAGE_SIZE = 10;
    public const int COMMENT_ROOT_PAGE_SIZE = 20;
    public const int MAX_PINNED_COMMENTS = 3;
    public const int MAX_PAGE_SIZE = 50;

    public bool AcceptsPartialReplyPages { get; init; }

    /// <inheritdoc />
    public override string ToString() => $"Platform collection {JobId} ({Kind})";
}
