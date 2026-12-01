namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>新报表的默认日期长度和分析参数。</summary>
public sealed record OperationsAnalyticsDefaults
{
    public int RecentDays { get; init; } = 14;
    public OperationsAnalyticsParameters Parameters { get; init; } = new();
}
