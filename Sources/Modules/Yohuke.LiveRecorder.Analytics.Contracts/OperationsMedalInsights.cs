namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>报告冻结时已知的勋章覆盖、主播分布和两种等级分组。</summary>
public sealed record OperationsMedalInsights(
    DateTime AsOfUtc,
    long TotalUsers,
    long CoveredUsers,
    long StaleUsers,
    DateTime? FirstObservedAtUtc,
    DateTime? LastObservedAtUtc,
    OperationsMedalStreamer[] Streamers,
    OperationsMedalLevelGroup[] StreamerLevels,
    OperationsMedalLevelGroup[] HighestLevels);
