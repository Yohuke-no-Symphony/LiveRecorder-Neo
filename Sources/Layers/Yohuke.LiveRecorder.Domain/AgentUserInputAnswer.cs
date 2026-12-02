using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>用户选定的答案、自填文字或跳过决定。</summary>
public sealed record AgentUserInputAnswer(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? OptionIndex = null);
