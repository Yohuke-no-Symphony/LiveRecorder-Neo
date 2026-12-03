namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>发布目录中的投稿信息及最近已发布的累计播放数。</summary>
public sealed record PlatformArchiveVideo(string Bvid, string Title, DateTime PublishedAtUtc, DateTime ObservedAtUtc,
    string? CoverUrl = null, int? DurationSeconds = null, long? LatestViews = null);
