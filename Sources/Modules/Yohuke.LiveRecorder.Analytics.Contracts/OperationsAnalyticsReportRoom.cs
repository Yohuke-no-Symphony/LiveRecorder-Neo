namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>直播间范围内的去重统计及只在该房间互动的用户数。</summary>
public sealed record OperationsAnalyticsReportRoom
{
    public string RoomId { get; init; } = "";
    public OperationsAnalyticsMetrics Metrics { get; init; } = new();
    public long ExclusiveUsers { get; init; }
}
