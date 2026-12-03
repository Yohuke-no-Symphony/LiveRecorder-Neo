namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>按稳定次序分页的主播档案结果。</summary>
public sealed record PlatformArchivePage<T>(IReadOnlyList<T> Items, int Page, int PageSize, long Total, int? NextPage);
