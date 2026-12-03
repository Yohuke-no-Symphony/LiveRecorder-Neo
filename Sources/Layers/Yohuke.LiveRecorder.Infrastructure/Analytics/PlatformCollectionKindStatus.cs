namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>单项资料采集的状态，包含最近一次可用观测及调度时间。</summary>
public sealed record PlatformCollectionKindStatus(string Kind, string State, DateTime? DueAtUtc,
    DateTime? ObservedAtUtc, string? Error)
{
    public bool AutomaticEnabled { get; init; } = true;
}
