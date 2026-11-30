namespace Yohuke.LiveRecorder.Transcoding.Contracts;

/// <summary>运营分析节点使用的任务并发、临时空间和传输设置。</summary>
public sealed record AnalyticsWorkerConfiguration
{
    public string TempDirectory { get; set; } = "";
    public int MaxConcurrentJobs { get; set; } = 1;
    public long MaxCacheBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public long MinimumFreeBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public long DownloadBytesPerSecond { get; set; }
    public long UploadBytesPerSecond { get; set; }
}
