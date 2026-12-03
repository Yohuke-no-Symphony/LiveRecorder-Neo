namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>主站采集的受限结构化结果；缺失计数保留未知，平台原始响应与凭据不回传。</summary>
public sealed record PlatformCollectionResult(string Status, string Kind, DateTime ObservedAtUtc,
    long? FollowerCount = null, PlatformVideoDirectory? Directory = null, PlatformVideoStatistics? Video = null,
    string? Error = null, int? RetryAfterSeconds = null, PlatformCommentPage? Comments = null);
