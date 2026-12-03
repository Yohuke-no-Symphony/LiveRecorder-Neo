namespace Yohuke.LiveRecorder.Domain;

/// <summary>某次公开视频目录采集中观测到的投稿。</summary>
public sealed class PlatformVideo : Entity
{
    public const string COLLECTION = "platform_videos";

    public string DirectoryJobId { get; init; } = "";
    public string StreamerId { get; init; } = "";
    public string StreamerUid { get; init; } = "";
    public string Bvid { get; init; } = "";
    public string Aid { get; init; } = "";
    public string Title { get; init; } = "";
    public string? CoverUrl { get; init; }
    public int? DurationSeconds { get; init; }
    public DateTime PublishedAtUtc { get; init; }
    public DateTime ObservedAtUtc { get; init; }
}
