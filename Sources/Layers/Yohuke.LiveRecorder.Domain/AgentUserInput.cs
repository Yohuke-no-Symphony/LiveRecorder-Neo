using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>Agent 在一次工具调用中提出的问题、选项及用户的答复。</summary>
public sealed record AgentUserInput(
    string Question,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentUserInputOption[]? Options,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentUserInputAnswer? Answer)
{
    public const string TOOL_NAME = "request_user_input";

    /// <summary>生成可用于分享和后续对话的问题与最终回答。</summary>
    public AgentUserInput ToTranscript() => this with
    {
        Options = null,
        Answer = Answer is null ? null : Answer with { OptionIndex = null }
    };
}
