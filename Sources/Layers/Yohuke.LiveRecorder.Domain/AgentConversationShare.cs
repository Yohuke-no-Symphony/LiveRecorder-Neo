namespace Yohuke.LiveRecorder.Domain;

/// <summary>由指定接收者读取的已发布会话版本。</summary>
public sealed class AgentConversationShare : Entity
{
    public string OwnerId { get; set; } = "";
    public string RecipientId { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string Revision { get; set; } = "";
    public string ThroughTurnId { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime PublishedAtUtc { get; set; }
    public string[] RequiredPermissions { get; set; } = [];
    public string[] SourceSessionIds { get; set; } = [];
}
