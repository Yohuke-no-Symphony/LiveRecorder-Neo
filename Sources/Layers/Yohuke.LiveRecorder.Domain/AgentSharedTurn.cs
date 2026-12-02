using System.Text.Json.Serialization;
using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>只含可展示内容的不可变分享回合，工具参数与执行回执不进入快照。</summary>
public sealed class AgentSharedTurn : Entity
{
    [JsonIgnore] public string ShareId { get; set; } = "";
    [JsonIgnore] public string ConversationId { get; set; } = "";
    [JsonIgnore] public string Revision { get; set; } = "";
    public string Question { get; set; } = "";
    public string Draft { get; set; } = "";
    public string State { get; set; } = "";
    public string Model { get; set; } = "";
    public OperationsQuestionMention[] Mentions { get; set; } = [];
    public List<OperationsQuestionMention[]> GuidanceMentions { get; set; } = [];
    public List<string> Guidance { get; set; } = [];
    public List<int> GuidanceActivityCounts { get; set; } = [];
    public List<int> GuidanceOffsets { get; set; } = [];
    public AgentSharedActivity[] Activities { get; set; } = [];
    public string[] ArtifactIds { get; set; } = [];
}
