using System.Text.Json.Nodes;

namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>查询得到的一页统计及其可引用的证据。</summary>
public sealed record OperationsQuestionToolPage
{
    public JsonNode? Data { get; init; }
    public AiAudienceEvidence? Evidence { get; init; }
    public int? NextPage { get; init; }
    public string? Error { get; init; }
}
