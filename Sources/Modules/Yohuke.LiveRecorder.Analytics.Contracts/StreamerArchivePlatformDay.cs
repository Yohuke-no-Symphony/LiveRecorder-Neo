namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>本地日期内最近的有效采样和已知投稿数。</summary>
public sealed record StreamerArchivePlatformDay(DateOnly Date, long? Followers, int? MedalAudience, long? MedalCovered,
    long? MedalHolders, int? GuardMembers, long? PublishedVideos);
