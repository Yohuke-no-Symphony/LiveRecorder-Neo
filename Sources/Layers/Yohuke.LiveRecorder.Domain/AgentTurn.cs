using System.Text.Json.Serialization;
using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>一个对话回合和其可恢复的执行状态。</summary>
public sealed class AgentTurn : Entity
{
    public string ConversationId { get; set; } = "";
    [JsonIgnore] public string OwnerId { get; set; } = "";
    [JsonIgnore] public bool ScopeTracked { get; set; }
    [JsonIgnore] public string[] RequiredPermissions { get; set; } = [];
    [JsonIgnore] public string[] SourceSessionIds { get; set; } = [];
    [JsonIgnore] public string[]? RawArchiveSessionIds { get; set; }
    public bool SharedCopy { get; set; }
    public string Question { get; set; } = "";
    public OperationsQuestionMention[] Mentions { get; set; } = [];
    public string ProviderId { get; set; } = "";
    public string ReasoningEffort { get; set; } = "Default";
    [JsonIgnore] public AiSettings? ModelSnapshot { get; set; }
    [JsonIgnore] public string? SystemPromptSnapshot { get; set; }
    [JsonIgnore] public string? PromptPresetId { get; set; }
    public string Model { get; set; } = "";
    public int CompactionCount { get; set; }
    public string Draft { get; set; } = "";
    public string State { get; set; } = "Queued";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<AgentActivity> Activities { get; set; } = [];
    [JsonIgnore] public string? SourceWorkspaceId { get; set; }
    public string? SourceTurnId { get; set; }
    public string? Error { get; set; }
    public string? LegacyJson { get; set; }
    public List<int> GuidanceActivityCounts { get; set; } = [];
    public List<int> GuidanceOffsets { get; set; } = [];
    public List<OperationsQuestionMention[]> GuidanceMentions { get; set; } = [];
    public List<string> Guidance { get; set; } = [];
    [JsonIgnore] public List<string> ModelGuidance { get; set; } = [];
    [JsonIgnore] public string ModelQuestion { get; set; } = "";
    public int ResumeCount { get; set; }
    [JsonIgnore] public int Attempt { get; set; }
    [JsonIgnore] public string? LeaseHash { get; set; }
    [JsonIgnore] public DateTime? LeaseUntilUtc { get; set; }
    [JsonIgnore] public bool CancelRequested { get; set; }
    [JsonIgnore] public string Kind { get; set; } = "chat";
}
