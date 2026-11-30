namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>通过阈值的一页用户，以及完整报表中可识别用户的分位数和付费统计。</summary>
public sealed record OperationsAnalyticsRankingPage(OperationsAnalyticsRankingItem[] Items, int Page, int PageSize, int Total,
    OperationsAnalyticsRankPercentiles[] Percentiles)
{
    public OperationsAnalyticsValueInsights? ValueInsights { get; init; }
}
