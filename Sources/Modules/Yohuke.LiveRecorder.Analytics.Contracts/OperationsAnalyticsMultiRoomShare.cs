namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个直播间的匹配用户、观测流水及其在完整匹配群体中的份额。</summary>
public sealed record OperationsAnalyticsMultiRoomShare(string RoomId, long Users, decimal? UserShare, decimal ObservedAmount,
    decimal? RevenueShare);
