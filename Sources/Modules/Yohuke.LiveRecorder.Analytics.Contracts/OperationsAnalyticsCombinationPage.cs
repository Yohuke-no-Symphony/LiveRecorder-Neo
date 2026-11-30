namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>按人数排序且属于固定报表快照的房间组合。</summary>
public sealed record OperationsAnalyticsCombinationPage(
    IReadOnlyList<OperationsAnalyticsCombination> Items, int Page, int PageSize, int Total);
