namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>主播平台档案中可比较的一次已发布观测。</summary>
public sealed record PlatformArchivePoint(string Id, DateTime ObservedAtUtc, string Status,
    IReadOnlyDictionary<string, decimal?> Metrics, decimal? Coverage = null);
