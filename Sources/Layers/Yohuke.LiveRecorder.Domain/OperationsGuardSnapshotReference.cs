namespace Yohuke.LiveRecorder.Domain;

/// <summary>创建报表时固定的已发布榜单及其观测完成时间。</summary>
public sealed record OperationsGuardSnapshotReference(string RoomId, string SnapshotId, DateTime ObservedAtUtc);
