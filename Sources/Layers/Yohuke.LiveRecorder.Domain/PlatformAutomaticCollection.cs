namespace Yohuke.LiveRecorder.Domain;

/// <summary>主播对各项定时或事件触发采集的偏好；历史目标延续原有行为。</summary>
public sealed class PlatformAutomaticCollection
{
    public bool Medals { get; init; } = true;
    public bool Guards { get; init; } = true;
    public bool Followers { get; init; } = true;
    public bool VideoDirectory { get; init; } = true;
    public bool VideoStatistics { get; init; } = true;
    public bool Videos => VideoDirectory || VideoStatistics;
}
