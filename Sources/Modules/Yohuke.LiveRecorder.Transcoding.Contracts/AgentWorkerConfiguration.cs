namespace Yohuke.LiveRecorder.Transcoding.Contracts;

/// <summary>Agent 节点使用的任务并发、工作目录及 Python 运行配置。</summary>
public sealed record AgentWorkerConfiguration
{
    public string PythonExecutable { get; set; } = "";
    public string PythonWorkDirectory { get; set; } = "";
    public int MaxConcurrentJobs { get; set; } = 1;
    public long MaxCacheBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public long MinimumFreeBytes { get; set; } = 2L * 1024 * 1024 * 1024;
}
