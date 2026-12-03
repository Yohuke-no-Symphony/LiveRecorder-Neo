using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>聚合重连与物理分段的一场录播。</summary>
public sealed class BroadcastSession : Entity
{
    public string StreamerId { get; set; } = "";
    public long RoomId { get; set; }
    public string Title { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string? CoverRelativePath { get; set; }
    public string DirectoryPath { get; set; } = "";
    public long LiveTime { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public DateTime LastMediaAtUtc { get; set; }
    public DateTime? LastMediaReceivedAtUtc { get; set; }
    public RecordingSessionLifecycleState? Lifecycle { get; set; }
    public string State { get; set; } = "Recording";
    public bool HasDanmu { get; set; }
    public RecordingCaptureMode CaptureMode { get; set; }
    public DateTime? PendingMedalCollectionAtUtc { get; set; }
    public string? TranslationDanmuPatternOverride { get; set; }
    public int ConfigurationRevision { get; set; } = 1;
    public long TotalBytes { get; set; }
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
    public List<string> ErrorArguments { get; set; } = [];
    public bool IsTrashed { get; set; }
    public SessionMediaState MediaState { get; set; }
    public SessionArchiveState ArchiveState { get; set; }
    public DateTime? ArchivePurgedFromTrashAtUtc { get; set; }
    public double? ArchiveDurationMs { get; set; }
    public double? ArchiveAnalysisDurationMs { get; set; }
    public List<SessionArchiveGap>? ArchiveAnalysisGaps { get; set; }
    public bool IsPermanent { get; set; }
    public DateTime? RetentionStartedAtUtc { get; set; }
    public int MediaRevision { get; set; } = 1;
    public string? MediaRevisionJobId { get; set; }
    public int MediaRevisionAttempt { get; set; }
    public bool IsHidden { get; set; }
    public List<string> GroupedSessionIds { get; set; } = [];
    public List<EventArchiveSource> EventSources { get; set; } = [];
    public bool ProjectionReady { get; set; } = true;
    public bool AutoTranscodeEligible { get; set; }
    public bool AutoTranscodeScheduled { get; set; }
    public string? RecordingAssignmentId { get; set; }
    public int RecordingGeneration { get; set; }
}
