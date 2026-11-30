namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>通过阈值的一页用户和完整报表的分位数。</summary>
public sealed record OperationsAnalyticsRankingPage(OperationsAnalyticsRankingItem[] Items, int Page, int PageSize, int Total,
    OperationsAnalyticsRankPercentiles[] Percentiles);
