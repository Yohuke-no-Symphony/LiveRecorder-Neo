namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>指定投稿目录统计批次的公开进度，不包含子任务的执行凭据。</summary>
public sealed record PlatformVideoStatisticsTaskSummary(
    long Total,
    long Queued,
    long Running,
    long Completed,
    long Failed,
    long Cancelled,
    long Skipped,
    DateTime? StartedAtUtc = null,
    DateTime? FinishedAtUtc = null,
    DateTime? LastUpdatedAtUtc = null,
    string? Error = null,
    long CompletedPages = 0,
    long CollectedComments = 0,
    string? WaitReason = null);
