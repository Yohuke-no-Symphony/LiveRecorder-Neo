namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>平台可见的一条主评论或楼中楼回复。</summary>
public sealed record PlatformCommentItem(string Rpid, string Uid, string Name, string Text, DateTime PublishedAtUtc,
    string? RootRpid, string? ParentRpid, long? Likes, long? ReplyCount, PlatformCommentEmoticon[]? Emoticons = null);
