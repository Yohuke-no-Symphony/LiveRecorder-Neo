namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>按发布时间排序的公开视频目录一页及平台声明的稿件总数。</summary>
public sealed record PlatformVideoDirectory(int Page, int PageSize, long TotalCount, PlatformVideoDirectoryItem[] Videos);
