namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>从互动房间数到付费房间数的去重人数，达到报表阈值的房间数归入尾组。</summary>
public sealed record OperationsAnalyticsPayingRoomFlow(int InteractionRooms, int PayingRooms, long Users);
