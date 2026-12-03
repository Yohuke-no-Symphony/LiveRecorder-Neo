namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个投稿评论版本及其视频、作者和楼层来源。</summary>
public sealed record ArchivedVideoComment(string StreamerId, string Bvid, string VideoTitle, string Rpid,
    string? RootRpid, string? ParentRpid, string Uid, string Name, string Text, DateTime PublishedAtUtc,
    DateTime ObservedAtUtc, long? Likes, long? ReplyCount, PlatformCommentEmoticon[]? Emoticons = null, bool IsClearedParent = false);
