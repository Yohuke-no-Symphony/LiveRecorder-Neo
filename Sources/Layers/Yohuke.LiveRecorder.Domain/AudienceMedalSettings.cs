namespace Yohuke.LiveRecorder.Domain;

/// <summary>录像上传后的公开粉丝牌墙采集策略和访问频率。</summary>
public sealed record AudienceMedalSettings
{
    public bool CollectAfterUpload { get; init; } = true;
    public int RefreshAfterDays { get; init; } = 7;
    public double RequestIntervalSeconds { get; init; } = 10;
    public string? WorkerId { get; init; }
    public string? AccountId { get; init; }

    /// <summary>验证观测有效期、请求间隔以及采集账号和节点标识。</summary>
    public bool IsValid() => RefreshAfterDays is >= 1 and <= 365
        && RequestIntervalSeconds is >= 0.1 and <= 86400 && (WorkerId is null || !string.IsNullOrWhiteSpace(WorkerId))
        && (AccountId is null || !string.IsNullOrWhiteSpace(AccountId));
}
