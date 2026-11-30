namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>从互动房间数到付费房间数的去重人数。房间数为 4 时表示 4 间及以上。</summary>
public sealed record OperationsAnalyticsPayingRoomFlow(int InteractionRooms, int PayingRooms, long Users);
