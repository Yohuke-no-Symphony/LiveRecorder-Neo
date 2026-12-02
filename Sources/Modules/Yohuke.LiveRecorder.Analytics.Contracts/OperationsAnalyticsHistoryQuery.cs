namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>按历史报表的类型、分析对象、覆盖的运营日和发布状态筛选。</summary>
public sealed record OperationsAnalyticsHistoryQuery
{
    public int? Page { get; init; }
    public string? Type { get; init; }
    public string[]? RoomIds { get; init; }
    public string[]? Uids { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public string? Status { get; init; }
}
