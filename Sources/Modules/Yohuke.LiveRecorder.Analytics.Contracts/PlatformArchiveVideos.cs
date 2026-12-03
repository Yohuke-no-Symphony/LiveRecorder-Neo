namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>最近已发布的视频目录，以及最新目录采集的状态。</summary>
public sealed record PlatformArchiveVideos(IReadOnlyList<PlatformArchiveVideo> Items, int Page, int PageSize,
    long Total, int? NextPage, string Status, DateTime? ObservedAtUtc, DateTime? FromUtc, bool? DirectoryComplete);
