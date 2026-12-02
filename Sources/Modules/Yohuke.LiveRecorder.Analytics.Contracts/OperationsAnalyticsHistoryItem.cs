namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>报表历史中展示的范围、主播和观众身份及作业状态。</summary>
public sealed record OperationsAnalyticsHistoryItem(string Id, string Title, OperationsAnalyticsQuery Query,
    IReadOnlyList<OperationsAnalyticsRoom> Rooms, string TimeZone, DateTime CreatedAtUtc, DateTime? FinishedAtUtc,
    string Status, bool CanDelete)
{
    public string? UserName { get; init; }
}
