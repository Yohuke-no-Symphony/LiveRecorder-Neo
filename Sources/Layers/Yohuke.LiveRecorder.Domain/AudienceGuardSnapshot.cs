namespace Yohuke.LiveRecorder.Domain;

/// <summary>房间大航海榜单的完整采样批次；仅 Published 状态可供分析与历史证据使用。</summary>
public sealed class AudienceGuardSnapshot : Entity
{
    public const string COLLECTION = "audience_guard_snapshots";
    public string StreamerId { get; set; } = "";
    public TaskProvenance? Provenance { get; init; }
    public long RoomId { get; set; }
    public string StreamerUid { get; set; } = "";
    public bool ArchiveCleanupPending { get; set; }
    public bool ArchiveDataPurged { get; set; }
    public string State { get; set; } = "Queued";
    public DateTime ObservedAtUtc { get; set; }
    public DateTime? CollectionStartedAtUtc { get; set; }
    public DateTime? PublishingStartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public int? ExpectedCount { get; set; }
    public int MemberCount { get; set; }
    public int? CompletedPages { get; set; }
    public int? TotalPages { get; set; }
    public string? CollectionWaitReason { get; set; }
    public string? Error { get; set; }
    public bool IsActive { get; set; } = true;
}
