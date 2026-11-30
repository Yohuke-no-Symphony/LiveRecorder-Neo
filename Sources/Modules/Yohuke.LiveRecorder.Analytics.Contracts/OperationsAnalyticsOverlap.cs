namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>两个所选房间的共享互动用户数，每对房间仅记录一次。</summary>
public sealed record OperationsAnalyticsOverlap
{
    public string RoomId { get; init; } = "";
    public string OtherRoomId { get; init; } = "";
    public long Users { get; init; }
}
