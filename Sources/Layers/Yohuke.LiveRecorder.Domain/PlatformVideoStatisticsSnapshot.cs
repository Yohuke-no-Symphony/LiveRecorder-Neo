namespace Yohuke.LiveRecorder.Domain;

/// <summary>某个投稿的公开播放与互动指标观测，空值表示平台未返回。</summary>
public sealed class PlatformVideoStatisticsSnapshot : Entity
{
    public const string COLLECTION = "platform_video_statistics";

    public string StreamerId { get; init; } = "";
    public string StreamerUid { get; init; } = "";
    public string Bvid { get; init; } = "";
    public DateTime ObservedAtUtc { get; init; }
    public long? Views { get; init; }
    public long? Likes { get; init; }
    public long? Coins { get; init; }
    public long? Favorites { get; init; }
    public long? Replies { get; init; }
    public string Status { get; init; } = "";
}
