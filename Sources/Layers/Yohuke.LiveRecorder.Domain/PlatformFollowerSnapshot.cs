namespace Yohuke.LiveRecorder.Domain;

/// <summary>保存直播主播在 B 站公开资料上的一次粉丝数观测。</summary>
public sealed class PlatformFollowerSnapshot : Entity
{
    public const string COLLECTION = "platform_follower_snapshots";

    public string StreamerId { get; init; } = "";
    public string StreamerUid { get; init; } = "";
    public DateTime ObservedAtUtc { get; init; }
    public long? Followers { get; init; }
    public string Status { get; init; } = "";
}
