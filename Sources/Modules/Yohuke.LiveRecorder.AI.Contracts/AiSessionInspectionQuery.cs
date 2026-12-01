namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>查询冻结场次的讨论窗口或分钟统计。</summary>
public sealed record AiSessionInspectionQuery
{
    public const string HOTSPOTS = "Hotspots";
    public const string METRICS = "Metrics";
    public const int MAXIMUM_PAGE_SIZE = 30;
    public const int DEFAULT_PAGE_SIZE = 12;

    public string Kind { get; init; } = "";
    public string? SourceId { get; init; }
    public double? FromMs { get; init; }
    public double? ToMs { get; init; }
    public bool Baseline { get; init; }
    public int? Cursor { get; init; }
    public int? Limit { get; init; }
}
