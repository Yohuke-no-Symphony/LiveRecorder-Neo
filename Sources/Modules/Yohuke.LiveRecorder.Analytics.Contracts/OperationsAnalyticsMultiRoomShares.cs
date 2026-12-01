namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>完整匹配群体的去重人数、观测流水和按直播间拆分的份额。</summary>
public sealed record OperationsAnalyticsMultiRoomShares(long MatchingUsers, decimal ObservedAmount,
    OperationsAnalyticsMultiRoomShare[] Rooms);
