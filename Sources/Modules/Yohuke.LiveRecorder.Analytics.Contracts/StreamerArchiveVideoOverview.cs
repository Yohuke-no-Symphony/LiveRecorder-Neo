namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>来自已发布目录的去重投稿数及目录覆盖边界。</summary>
public sealed record StreamerArchiveVideoOverview(long? PublishedCount, DateTime? DirectoryObservedAtUtc, DateTime? CoverageFromUtc,
    bool DirectoryComplete, bool IsRangeCovered);
