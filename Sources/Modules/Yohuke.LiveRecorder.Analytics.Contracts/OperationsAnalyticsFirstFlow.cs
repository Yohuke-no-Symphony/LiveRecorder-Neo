namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>期内首次互动房间和首次产生流水的房间之间的去重人数。</summary>
public sealed record OperationsAnalyticsFirstFlow
{
    public string FirstRoomId { get; init; } = "";
    public string? RevenueRoomId { get; init; }
    public long Users { get; init; }
}
