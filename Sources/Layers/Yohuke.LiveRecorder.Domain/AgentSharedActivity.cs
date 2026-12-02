using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>分享快照中的工具状态、正文位置及公开问答。</summary>
public sealed record AgentSharedActivity(string Name, string State, int DraftOffset)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgentUserInput? UserInput { get; init; }
}
