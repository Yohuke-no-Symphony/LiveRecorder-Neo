namespace Yohuke.LiveRecorder.Domain;

/// <summary>已发现根评论的回复数与最近轮查进度。</summary>
public sealed class PlatformCommentThread : Entity
{
    public const string COLLECTION = "platform_comment_threads";

    public string StreamerId { get; init; } = "";
    public string Aid { get; init; } = "";
    public string Rpid { get; init; } = "";
    public long? ReplyCount { get; set; }
    public long? ScannedReplyCount { get; set; }
    public DateTime LastAttemptedAtUtc { get; set; }
    public DateTime? LastCheckedAtUtc { get; set; }
}
