namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>连续互动跨度区间的段数与去重人数。上限为右开边界。</summary>
public sealed record OperationsAnalyticsContinuousBucket(int MinMinutes, int? MaxMinutes, long Segments, long Users);
