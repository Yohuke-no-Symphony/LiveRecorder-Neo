namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个直播间的已冻结榜单来源、档位覆盖和归档付费分组。</summary>
public sealed record OperationsGuardRoom(string RoomId, string? SnapshotId, DateTime? ObservedAtUtc, string Status,
    long CoveredUsers, OperationsGuardGroup[] Groups);
