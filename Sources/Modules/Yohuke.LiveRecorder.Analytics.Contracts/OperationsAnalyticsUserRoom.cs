namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个 UID 在指定直播间的互动、流水及本地分时统计。</summary>
public sealed record OperationsAnalyticsUserRoom
{
    public string RoomId { get; init; } = "";
    public OperationsAnalyticsMetrics Metrics { get; init; } = new();
    public DateTime? FirstInteractionAtUtc { get; init; }
    public DateTime? FirstRevenueAtUtc { get; init; }
    public Dictionary<int, long> InteractionsByHour { get; init; } = [];
}
