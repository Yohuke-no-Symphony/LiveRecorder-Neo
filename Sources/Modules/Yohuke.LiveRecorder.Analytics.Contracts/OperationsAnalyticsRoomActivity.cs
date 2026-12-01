namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个房间内的发言人数与单房、多房用户的活跃度。</summary>
public sealed record OperationsAnalyticsRoomActivity(
    string RoomId, long SpeakingUsers, OperationsAnalyticsActivityCohort SingleRoom, OperationsAnalyticsActivityCohort MultiRoom);
