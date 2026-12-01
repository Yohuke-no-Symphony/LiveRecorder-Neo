namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>固定报表范围、覆盖情况及工作节点应读取的索引成品。</summary>
public sealed record OperationsAnalyticsReportInput
{
    public string ReportId { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public string TimeZone { get; init; } = "UTC";
    public OperationsAnalyticsQuery Query { get; init; } = new();
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public DateTime? AsOfUtc { get; init; }
    public OperationsAnalyticsRoom[] Rooms { get; init; } = [];
    public OperationsAnalyticsCoverage Coverage { get; init; } = new();
    public OperationsAnalyticsReportSource[] Sources { get; init; } = [];
}
