namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>公开视频的稳定标识和目录元数据。</summary>
public sealed record PlatformVideoDirectoryItem(string Bvid, string Aid, string StreamerUid, string Title,
    DateTime PublishedAtUtc, string? CoverUrl = null, int? DurationSeconds = null);
