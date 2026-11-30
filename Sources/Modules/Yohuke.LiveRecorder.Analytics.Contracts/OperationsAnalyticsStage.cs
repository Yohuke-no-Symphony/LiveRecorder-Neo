namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>运营统计任务一个步骤的状态、百分比和已记录耗时。</summary>
public sealed record OperationsAnalyticsStage(string Id, string State, double Progress,
    DateTime? StartedAtUtc, DateTime? FinishedAtUtc, double ElapsedMs, string? ErrorCode = null);
