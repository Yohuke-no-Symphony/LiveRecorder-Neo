namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>在恰好这组房间互动的用户数及其观测流水。</summary>
public sealed record OperationsAnalyticsCombination
{
    public string[] RoomIds { get; init; } = [];
    public long Users { get; init; }
    public decimal ObservedAmount { get; init; }
}
