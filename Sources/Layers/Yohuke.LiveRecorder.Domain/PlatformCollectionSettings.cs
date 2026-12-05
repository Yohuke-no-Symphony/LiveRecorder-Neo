namespace Yohuke.LiveRecorder.Domain;

/// <summary>平台资料采集的默认节点、节流及各业务类型的策略。</summary>
public sealed record PlatformCollectionSettings
{
    public string? WorkerId { get; init; }
    public string? AccountId { get; init; }
    public double RequestIntervalSeconds { get; init; } = 10;
    public bool ParallelCollectionEnabled { get; init; }
    public string[] CollectionAccountIds { get; init; } = [];
    public int? RateLimitRetryMinutes { get; init; }
    public bool MedalsEnabled { get; init; } = true;
    public bool CollectMedalsAfterUpload { get; init; } = true;
    public int MedalRefreshAfterDays { get; init; } = 7;
    public bool GuardsEnabled { get; init; } = true;
    public int GuardIntervalHours { get; init; } = 24;
    public string? GuardCron { get; init; }
    public bool GuardCollectDuringRecording { get; init; } = true;
    public int GuardRecordingIntervalMinutes { get; init; } = 60;
    public string? GuardRecordingCron { get; init; }
    public bool FollowersEnabled { get; init; }
    public int FollowerIntervalHours { get; init; } = 24;
    public string? FollowerCron { get; init; }
    public bool VideosEnabled { get; init; }
    public bool VideoCommentsEnabled { get; init; }
    public int VideoIntervalHours { get; init; } = 24;
    public string? VideoCron { get; init; }
    public int? VideoLookbackDays { get; init; } = 90;

    /// <summary>延续旧版粉丝牌策略和已选节点及账号。</summary>
    public PlatformCollectionSettings WithLegacyMedals(AudienceMedalSettings previous) => this with
    {
        WorkerId = previous.WorkerId, AccountId = previous.AccountId, RequestIntervalSeconds = previous.RequestIntervalSeconds,
        CollectMedalsAfterUpload = previous.CollectAfterUpload, MedalRefreshAfterDays = previous.RefreshAfterDays
    };

    /// <summary>按旧版设置接口的表示方式返回同一节点和粉丝牌策略。</summary>
    public AudienceMedalSettings ToLegacyMedals() => new()
    {
        WorkerId = WorkerId, AccountId = AccountId, RequestIntervalSeconds = RequestIntervalSeconds,
        CollectAfterUpload = CollectMedalsAfterUpload, RefreshAfterDays = MedalRefreshAfterDays
    };

    /// <summary>校验各采集频率、视频回溯范围和可选节点及账号标识。</summary>
    public bool IsValid() => ToLegacyMedals().IsValid() && RateLimitRetryMinutes is null or >= 1 and <= 1440 &&
        CollectionAccountIds is not null && CollectionAccountIds.All(id => !string.IsNullOrWhiteSpace(id)) &&
        CollectionAccountIds.Distinct(StringComparer.Ordinal).Count() == CollectionAccountIds.Length &&
        GuardIntervalHours is >= 1 and <= 720 &&
        GuardRecordingIntervalMinutes is >= 15 and <= 1440 && FollowerIntervalHours is >= 1 and <= 720 &&
        VideoIntervalHours is >= 1 and <= 720 && VideoLookbackDays is null or >= 1 and <= 36500 &&
        PlatformCollectionCron.IsValid(GuardCron) && PlatformCollectionCron.IsValid(GuardRecordingCron) &&
        PlatformCollectionCron.IsValid(FollowerCron) && PlatformCollectionCron.IsValid(VideoCron);
}
