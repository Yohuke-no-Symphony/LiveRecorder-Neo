using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>发言在 UTC 分钟内的精确时间以及归档来源。</summary>
public readonly record struct OperationsAnalyticsDanmuFact(
    int OffsetTicks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Sequence = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double SourceOffsetMs = 0);
