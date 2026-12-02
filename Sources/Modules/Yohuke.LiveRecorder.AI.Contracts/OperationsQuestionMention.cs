using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>原始问句中已选择身份的 UTF-16 范围。</summary>
public sealed record OperationsQuestionMention(string Kind, string Id, int Start, int Length)
{
    [JsonIgnore]
    public string? StreamerUid { get; init; }
}
