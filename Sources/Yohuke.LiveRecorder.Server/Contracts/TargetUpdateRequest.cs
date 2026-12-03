using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>录制目标的管理设置。</summary>
public sealed record TargetUpdateRequest(bool Enabled = true, string? AccountId = null, int? Quality = null,
    bool? RecordDanmu = null, long? SegmentBytes = null, RecordingCaptureMode? CaptureMode = null);
