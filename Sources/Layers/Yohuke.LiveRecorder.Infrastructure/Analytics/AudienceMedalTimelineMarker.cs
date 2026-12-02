namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>用于在观众的勋章墙时间轴上定位一次观测。</summary>
public sealed record AudienceMedalTimelineMarker(string Id, DateTime ObservedAtUtc, string Status);
