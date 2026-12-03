namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>最近一次已完成场次采样的观众样本及粉丝牌覆盖。</summary>
public sealed record StreamerArchiveMedalOverview(DateTime ObservedAtUtc, int Audience, long Covered, long MedalHolders, decimal? Coverage);
