namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>采样结果、可见条目及平台建议的重试等待时间。</summary>
public sealed record AudienceMedalWorkerResult(string Status, AudienceMedalWorkerBadge[] Medals,
    string? Error = null, int? RetryAfterSeconds = null)
{
    public const int MAX_MEDALS = 5000;
    public const int MAX_LEVEL = 1000;
    public const int MAX_NAME_LENGTH = 128;
}
