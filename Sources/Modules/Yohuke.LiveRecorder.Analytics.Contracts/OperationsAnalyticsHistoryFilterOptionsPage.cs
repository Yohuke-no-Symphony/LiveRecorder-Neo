namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>当前账号历史中按身份去重后的一页筛选候选。</summary>
public sealed record OperationsAnalyticsHistoryFilterOptionsPage(IReadOnlyList<OperationsAnalyticsHistoryFilterOption> Items,
    int Page, bool HasMore);
