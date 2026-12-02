using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>一次工具调用的确认状态和持久回执。</summary>
public sealed class AgentActivity
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int DraftOffset { get; set; }
    public string Arguments { get; set; } = "{}";
    public string Output { get; set; } = "";
    public string State { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgentUserInput? UserInput { get; set; }
}
