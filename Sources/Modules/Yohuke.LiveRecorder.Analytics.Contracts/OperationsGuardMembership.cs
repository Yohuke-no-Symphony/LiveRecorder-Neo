namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>观众在报表直播间的榜单观测及所选期间已归档的大航海交易。</summary>
public sealed record OperationsGuardMembership(string RoomId, string? SnapshotId, DateTime? ObservedAtUtc,
    int? GuardLevel, int? AccompanyDays, string Status, long GuardCount, decimal GuardAmount);
