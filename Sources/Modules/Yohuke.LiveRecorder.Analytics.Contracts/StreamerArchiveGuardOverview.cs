namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>最近一次已发布大航海批次的总量和覆盖。</summary>
public sealed record StreamerArchiveGuardOverview(DateTime ObservedAtUtc, int MemberCount, int? ExpectedCount, decimal? Coverage);
