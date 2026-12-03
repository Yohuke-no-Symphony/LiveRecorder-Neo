namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>所选日期内开播场次及分摊到各日期的直播时长。</summary>
public sealed record StreamerArchiveLiveOverview(long SessionCount, double DurationMs, IReadOnlyList<StreamerArchiveLiveDay> Daily);
