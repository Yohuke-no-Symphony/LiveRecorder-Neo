namespace Yohuke.LiveRecorder.Domain;

/// <summary>由独立链接发布的不可变会话快照。</summary>
public sealed class AgentConversationShare : Entity
{
    public string OwnerId { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string? Token { get; set; }
    public bool AllowUnprivilegedView { get; set; }
    public string Revision { get; set; } = "";
    public string ThroughTurnId { get; set; } = "";
    public string ThroughQuestion { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime PublishedAtUtc { get; set; }
    public string[] RequiredPermissions { get; set; } = [];
    public string[] SourceSessionIds { get; set; } = [];
    public string[]? RawArchiveSessionIds { get; set; }
}
