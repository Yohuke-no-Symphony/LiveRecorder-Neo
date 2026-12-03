using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>根据采集队列的实际状态与已记录时间生成管理列表和报告共用的阶段详情。</summary>
public static class AudienceMedalStages
{
    /// <summary>返回准备观众和采集粉丝牌两个阶段，历史数据缺失的时间保留为空。</summary>
    public static IReadOnlyList<TaskStageSummary> Summarize(AudienceMedalJob job)
    {
        var prepared = job.PreparedAtUtc.HasValue || job.Total > 0 || job.Processed > 0
            || job.CollectionStartedAtUtc.HasValue || job.ExecutingWorkerId is not null
            || job.State is "Queued" or "Running" or "Paused" or "Completed";
        var preparationState = prepared ? "Completed" : job.State switch
        {
            "Failed" or "Cancelled" => job.State,
            _ => job.PreparationStartedAtUtc.HasValue ? "Running" : "Waiting"
        };
        var preparationEnd = prepared ? job.PreparedAtUtc : job.FinishedAtUtc;
        var preparation = new TaskStageSummary
        {
            Id = "Preparing", State = preparationState, Progress = prepared ? 100 : null,
            StartedAtUtc = job.PreparationStartedAtUtc, FinishedAtUtc = preparationEnd,
            ElapsedMs = Duration(job.PreparationStartedAtUtc, preparationEnd),
            Error = preparationState == "Failed" ? job.Error : null,
            Metrics = prepared ? [new("totalViewers", job.Total)] : []
        };

        var collectionState = job.State switch
        {
            "Preparing" => "Pending",
            "Failed" or "Cancelled" when !prepared => "Skipped",
            "Completed" when job.Total == 0 => "Skipped",
            "Queued" when (job.CollectionStartedAtUtc.HasValue || job.Processed > 0) && !job.WaitingForWorker &&
                (job.CollectionWaitReason is null || PlatformCollectionTaskStages.IsRequestDelay(job.CollectionWaitReason)) => "Running",
            "Queued" or "Paused" => "Waiting",
            "Running" when job.WaitingForWorker || job.CollectionWaitReason is not null &&
                !PlatformCollectionTaskStages.IsRequestDelay(job.CollectionWaitReason) => "Waiting",
            _ => job.State
        };
        var substate = job.State switch
        {
            "Paused" => job.Error ?? "Paused",
            "Queued" or "Running" => job.CollectionWaitReason ?? (job.WaitingForWorker ? "WaitingForWorker" : null),
            _ => null
        };
        var collectionEnd = collectionState is "Completed" or "Failed" or "Cancelled" ? job.FinishedAtUtc : null;
        var collection = new TaskStageSummary
        {
            Id = "CollectingMedals", State = collectionState, Substate = collectionState == "Running" ? null : substate,
            StartedAtUtc = job.CollectionStartedAtUtc, FinishedAtUtc = collectionEnd,
            ElapsedMs = Duration(job.CollectionStartedAtUtc, collectionEnd),
            Progress = job.Total > 0 ? Math.Clamp(job.Processed * 100d / job.Total, 0, 100) : null,
            Metrics = prepared ? Counts(job) : [],
            Error = collectionState == "Failed" ? job.Error : null
        };
        return [preparation, collection];
    }

    private static List<TaskMetric> Counts(AudienceMedalJob job)
    {
        List<TaskMetric> metrics =
        [
            new("totalViewers", job.Total), new("processedViewers", job.Processed),
            new("visibleWalls", job.Succeeded), new("hiddenWalls", job.Hidden), new("failedWalls", job.Failed)
        ];
        var skipped = job.Processed - job.Succeeded - job.Hidden - job.Failed;
        if (skipped > 0)
        {
            metrics.Add(new("skippedViewers", skipped));
        }
        return metrics;
    }

    private static double? Duration(DateTime? start, DateTime? end) =>
        start.HasValue && end >= start ? (end - start)?.TotalMilliseconds : null;
}
