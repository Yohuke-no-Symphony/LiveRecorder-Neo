namespace Yohuke.LiveRecorder.Domain;

/// <summary>全站公开粉丝牌墙采集周期和访问频率。</summary>
public sealed record AudienceMedalSettings
{
    public bool Enabled { get; init; }
    public int ScanIntervalMinutes { get; init; } = 60;
    public int RefreshAfterDays { get; init; } = 7;
    public double RequestIntervalSeconds { get; init; } = 10;
    public string? WorkerId { get; init; }
    public string? AccountId { get; init; }

    /// <summary>验证管理员可以保存的周期、间隔及绑定账号标识。</summary>
    public bool IsValid() => ScanIntervalMinutes is >= 1 and <= 10080 && RefreshAfterDays is >= 1 and <= 365
        && RequestIntervalSeconds is >= 0.1 and <= 86400 && (WorkerId is null || !string.IsNullOrWhiteSpace(WorkerId))
        && (AccountId is null || !string.IsNullOrWhiteSpace(AccountId));
}
