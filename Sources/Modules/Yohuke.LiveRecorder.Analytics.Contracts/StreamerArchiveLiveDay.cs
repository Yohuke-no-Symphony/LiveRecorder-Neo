namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>本地日期内开始的场次和落在该日期内的时长。</summary>
public sealed record StreamerArchiveLiveDay(DateOnly Date, long SessionCount, double DurationMs);
