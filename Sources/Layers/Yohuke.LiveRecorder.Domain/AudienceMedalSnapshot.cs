namespace Yohuke.LiveRecorder.Domain;

/// <summary>一次公开墙请求的不可变观测，记录当时的账号和可见范围。</summary>
public sealed record AudienceMedalSnapshot
{
    public const string COLLECTION = "audience_medal_snapshots";

    public string Id { get; init; } = "";
    public string? JobId { get; init; }
    public string Uid { get; init; } = "";
    public DateTime ObservedAtUtc { get; init; }
    public string Status { get; init; } = "Failed";
    public string AccountId { get; init; } = "";
    public string? SameStateAsId { get; init; }
    public AudienceMedalBadge[] Medals { get; init; } = [];
    public AudienceMedalChange[] Changes { get; init; } = [];
    public string? Error { get; init; }
}
