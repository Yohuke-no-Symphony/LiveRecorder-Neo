using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>账号拥有的独立分析会话及其固定执行节点。</summary>
public sealed class AgentConversation : Entity
{
    [JsonIgnore] public string OwnerId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? PresetId { get; set; }
    [JsonIgnore] public string TitleState { get; set; } = "Existing";
    [JsonIgnore] public string? TitleTurnId { get; set; }
    [JsonIgnore] public string? TitleLeaseHash { get; set; }
    [JsonIgnore] public DateTime? TitleLeaseUntilUtc { get; set; }
    [JsonIgnore] public int? TitlePromptTokens { get; set; }
    [JsonIgnore] public int? TitleCompletionTokens { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? WorkerId { get; set; }
    public string? ParentId { get; set; }
    [JsonIgnore] public string? BaseWorkspaceId { get; set; }
    public string? BaseTurnId { get; set; }
    [JsonIgnore] public bool Deleted { get; set; }
    [JsonIgnore] public bool Initializing { get; set; }
    [JsonIgnore] public string? ForkKey { get; set; }
    [JsonIgnore] public string? JoinedShareId { get; set; }
    [JsonIgnore] public string[] RequiredPermissions { get; set; } = [];
    [JsonIgnore] public string[] SourceSessionIds { get; set; } = [];
    [JsonIgnore] public string[]? RawArchiveSessionIds { get; set; }
    [JsonIgnore] public string[] SourceWorkspaceIds { get; set; } = [];
    [JsonIgnore] public bool CatalogCleaned { get; set; }
    [JsonIgnore] public bool WorkspaceCleaned { get; set; }
}
