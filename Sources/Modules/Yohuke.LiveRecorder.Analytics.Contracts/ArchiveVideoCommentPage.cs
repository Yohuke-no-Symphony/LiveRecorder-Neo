namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个视频或根楼的评论分页及视频采集覆盖情况。</summary>
public sealed record ArchiveVideoCommentPage(IReadOnlyList<ArchivedVideoComment> Items, int Page, int PageSize,
    long Total, int? NextPage, long ArchivedCount, string Coverage, IReadOnlyDictionary<string, long> ArchivedReplies);
