namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>以稿件和楼主评论为界的一页公开评论。</summary>
public sealed record PlatformCommentPage(string Aid, string? RootRpid, int Page, int PageSize, bool HasMore, PlatformCommentItem[] Items, string? NextCursor = null)
{
    public bool HasSkippedReplies { get; init; }
}
