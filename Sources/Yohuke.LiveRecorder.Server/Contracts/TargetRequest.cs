using Yohuke.LiveRecorder.Application.Bilibili;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>新增录制目标。</summary>
public sealed record TargetRequest(long RoomId, string? AccountId = null, bool Enabled = true,
    RecordingCaptureMode? CaptureMode = null, bool? VideoEnabled = null, bool? LiveDataEnabled = null,
    bool? DataCollectionEnabled = null)
{
    internal bool HasCaptureSelection => VideoEnabled.HasValue || LiveDataEnabled.HasValue || DataCollectionEnabled.HasValue;

    internal Streamer CreateTarget(LiveRoomSnapshot room, Streamer? previous, bool defaultLiveData)
    {
        var target = new Streamer
        {
            RoomId = room.RoomId, Uid = room.Uid, Name = room.Name, AvatarUrl = room.AvatarUrl,
            AccountId = AccountId, Enabled = Enabled, DataCollectionEnabled = DataCollectionEnabled ?? previous?.DataCollectionEnabled ?? false,
            CaptureMode = CaptureMode ?? previous?.CaptureMode ?? RecordingCaptureMode.Video, RecordDanmu = previous?.RecordDanmu,
            DirectoryName = MediaPaths.SafeName(room.Name) + "_" + room.Uid
        };
        if (VideoEnabled.HasValue || LiveDataEnabled.HasValue)
        {
            target.SetLiveCapture(VideoEnabled ?? true, LiveDataEnabled ?? defaultLiveData, LiveDataEnabled, defaultLiveData);
        }
        return target;
    }
}
