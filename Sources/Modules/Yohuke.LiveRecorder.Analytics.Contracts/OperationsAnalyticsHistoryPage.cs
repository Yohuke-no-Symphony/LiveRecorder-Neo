namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>按创建时间降序排列的账号私有报表历史。</summary>
public sealed record OperationsAnalyticsHistoryPage(IReadOnlyList<OperationsAnalyticsHistoryItem> Items, int Page, int PageSize, long Total);
