namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>用户在一个直播间的互动量和观测流水。</summary>
public sealed record OperationsAnalyticsRankingRoom(string RoomId, long InteractionCount, decimal ObservedAmount);
