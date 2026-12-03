namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>比较同一主播、数据类型和稿件的两份观测。</summary>
public sealed record PlatformArchiveComparison(PlatformArchivePoint Before, PlatformArchivePoint After,
    IReadOnlyDictionary<string, decimal?> Delta);
