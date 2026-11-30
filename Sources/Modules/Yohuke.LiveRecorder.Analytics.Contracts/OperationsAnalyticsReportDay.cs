namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>服务器本地某日内的互动和流水。</summary>
public sealed record OperationsAnalyticsReportDay
{
    public DateOnly Date { get; init; }
    public OperationsAnalyticsMetrics Metrics { get; init; } = new();
}
