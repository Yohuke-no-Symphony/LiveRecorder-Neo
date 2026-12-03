using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>采集操作所需的主播和录制状态。</summary>
public sealed record CollectionTargetResponse(string Id, string Name, long RoomId, bool IsMonitored, bool Enabled,
    bool DataCollectionEnabled, string State, string? AccountId, int? Quality, bool? RecordDanmu, long? SegmentBytes,
    RecordingCaptureMode CaptureMode, string? Error, bool VideoEnabled, bool LiveDataEnabled)
{
    internal static CollectionTargetResponse From(Streamer target, bool defaultLiveData)
    {
        var (video, liveData) = target.GetLiveCapture(defaultLiveData);
        return new(target.Id, target.Name, target.RoomId, target.IsMonitored, target.Enabled,
            target.DataCollectionEnabled == true, target.State, target.AccountId, target.Quality, target.RecordDanmu,
            target.SegmentBytes, target.CaptureMode, target.Error is null ? null
                : LocalizedText.Format(nameof(MessageCode.RECORDING_CAPTURE_FAILED), ""), video, liveData);
    }
}
