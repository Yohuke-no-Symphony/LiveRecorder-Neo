namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>选择区间的公开平台聚合与按日观测。</summary>
public sealed record StreamerArchivePlatformOverview(StreamerArchiveFollowerOverview? Followers, StreamerArchiveMedalOverview? Medals,
    StreamerArchiveGuardOverview? Guards, StreamerArchiveVideoOverview Videos, IReadOnlyList<StreamerArchivePlatformDay> Daily);
