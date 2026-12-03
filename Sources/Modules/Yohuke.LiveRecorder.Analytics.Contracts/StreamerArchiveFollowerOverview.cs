namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>区间内最近的粉丝数及首末有效观测的变化。</summary>
public sealed record StreamerArchiveFollowerOverview(DateTime ObservedAtUtc, long Value, long? Change, int SampleCount);
