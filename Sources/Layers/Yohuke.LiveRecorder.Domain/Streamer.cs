using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>主播资料及持续录制目标。</summary>
public sealed class Streamer : Entity
{
    public long Uid { get; set; }
    public long RoomId { get; set; }
    public string Name { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
    public string? AvatarRelativePath { get; set; }
    public string DirectoryName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool IsMonitored { get; set; } = true;
    public bool? DataCollectionEnabled { get; set; }
    public PlatformAutomaticCollection AutomaticCollection { get; set; } = new();
    public string? AccountId { get; set; }
    public int? Quality { get; set; }
    public bool? RecordDanmu { get; set; }
    public RecordingCaptureMode CaptureMode { get; set; }
    public long? SegmentBytes { get; set; }
    public bool IsLive { get; set; }
    public string State { get; set; } = "Waiting";
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
    public List<string> ErrorArguments { get; set; } = [];
    public DateTime? LastCheckedAtUtc { get; set; }

    /// <summary>从现有录制配置解析录像和直播事件的实际开关。</summary>
    public (bool Video, bool LiveData) GetLiveCapture(bool defaultLiveData)
    {
        var active = Enabled && IsMonitored;
        return (active && CaptureMode == RecordingCaptureMode.Video,
            active && (CaptureMode == RecordingCaptureMode.DataOnly || (RecordDanmu ?? defaultLiveData)));
    }

    /// <summary>以兼容旧录制节点的格式保存两项独立选择。</summary>
    public void SetLiveCapture(bool video, bool liveData, bool? liveDataPreference, bool defaultLiveData)
    {
        Enabled = video || liveData;
        IsMonitored |= Enabled;
        CaptureMode = !video && liveData ? RecordingCaptureMode.DataOnly : RecordingCaptureMode.Video;
        RecordDanmu = video && (liveDataPreference ?? defaultLiveData) != liveData ? liveData : liveDataPreference;
    }
}
