using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>有界场次工具响应及在当前分片可引用的已校验统计。</summary>
public sealed record AiSessionInspectionPage
{
    public const string METRICS_FORBIDDEN = "AI_SESSION_METRICS_FORBIDDEN";

    public IReadOnlyList<AiHotspotWindow> Windows { get; init; } = [];
    public IReadOnlyList<AiMetricBucket> Buckets { get; init; } = [];
    public string? SourceId { get; init; }
    public double? FromMs { get; init; }
    public double? ToMs { get; init; }
    public int? NextCursor { get; init; }
    public int SourceCount { get; init; }
    public int AvailableSourceCount { get; init; }
    public string? Error { get; init; }
    public string? Revision { get; init; }
    public AiAudienceEvidence? Evidence { get; init; }
}
