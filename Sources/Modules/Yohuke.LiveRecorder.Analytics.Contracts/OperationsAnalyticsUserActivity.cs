namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>所选范围内一个用户的发言活跃度及最长连续互动跨度。</summary>
public sealed record OperationsAnalyticsUserActivity
{
    public int ActiveDays { get; init; }
    public int ActiveSessions { get; init; }
    public bool RevisitEligible { get; init; }
    public bool Returned { get; init; }
    public bool HasShortRoomOverlap { get; init; }
    public long ContinuousSegments { get; init; }
    public double LongestContinuousDurationMs { get; init; }
}
