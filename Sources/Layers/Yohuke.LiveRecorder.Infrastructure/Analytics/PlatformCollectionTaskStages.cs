using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>根据平台采集的实际状态和已记录时点生成任务阶段。</summary>
public static class PlatformCollectionTaskStages
{
    /// <summary>返回关注数或投稿目录的采集与发布阶段，并为投稿目录附上当前统计批次。</summary>
    public static IReadOnlyList<TaskStageSummary> Summarize(PlatformCollectionJob job, PlatformVideoStatisticsTaskSummary? statistics = null,
        PlatformVideoStatisticsTaskSummary? comments = null, PlatformVideoStatisticsTaskSummary? replies = null)
    {
        var isDirectory = job.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY;
        var published = job.State == "Completed" && (!isDirectory || job.DirectoryComplete);
        var claimed = job.CollectionStartedAtUtc.HasValue || job.RequestStartedAtUtc.HasValue || job.WorkerId is not null ||
            job.ObservedAtUtc.HasValue || job.PublishingStartedAtUtc.HasValue || job.Page > 1 ||
            job.State is "Running" or "Completed" or "Unavailable";
        var stageId = isDirectory ? PlatformCollectionAssignment.VIDEO_DIRECTORY_STAGE : "CollectingFollowers";
        var waitReason = job.State switch
        {
            "WaitingForAccount" => job.Error ?? "AccountUnavailable",
            "Queued" => job.Error ?? (claimed ? null : "AwaitingAssignment"),
            _ => null
        };
        var failure = job.State switch
        {
            "Failed" or "Unavailable" => "Failed",
            "Cancelled" => "Cancelled",
            _ => null
        };
        var stages = CollectionStages(stageId, claimed, published, failure, waitReason, job.Error, job.CreatedAtUtc,
            job.CollectionStartedAtUtc, job.PublishingStartedAtUtc, job.PublishedAtUtc, job.FinishedAtUtc,
            isDirectory ? DirectoryCounts(job) : [], null);
        if (isDirectory)
        {
            stages.Add(VideoStatisticsStage(job, published, failure, statistics));
            if (job.CollectVideoComments || comments is not null || replies is not null)
            {
                var discovering = !job.ArchiveDataPurged && (!published || job.StatisticsBatchId is not null ||
                    !job.AutomaticStatisticsSkipped && job.StatisticsScheduledAtUtc is null);
                stages.Add(CommentStage("CollectingVideoComments", comments, discovering, failure));
                stages.Add(CommentStage("CollectingVideoReplies", replies,
                    discovering || comments is { Queued: > 0 } or { Running: > 0 }, failure));
            }
        }
        return stages;
    }

    /// <summary>返回大航海榜单的领取、分页采集与发布阶段。</summary>
    public static IReadOnlyList<TaskStageSummary> Summarize(AudienceGuardSnapshot snapshot, int? nextPage = null,
        int? totalPages = null, string? workerId = null)
    {
        var completedPages = snapshot.CompletedPages ?? (nextPage > 1 ? nextPage - 1 : null);
        var expectedPages = snapshot.TotalPages ?? totalPages;
        List<TaskMetric> metrics = [];
        AddCount(metrics, "expectedMembers", snapshot.ExpectedCount);
        if (snapshot.ExpectedCount.HasValue || snapshot.MemberCount > 0 || snapshot.State == "Published")
        {
            metrics.Add(new("collectedMembers", snapshot.MemberCount));
        }
        AddCount(metrics, "completedPages", completedPages);
        AddCount(metrics, "totalPages", expectedPages);
        double? progress = expectedPages > 0 && completedPages.HasValue ? Progress(completedPages.Value, expectedPages.Value) : null;
        var published = snapshot.State == "Published";
        var claimed = snapshot.CollectionStartedAtUtc.HasValue || snapshot.PublishingStartedAtUtc.HasValue ||
            workerId is not null || snapshot.ExpectedCount.HasValue || completedPages > 0 || snapshot.State is "Running" or "Published";
        var failure = snapshot.State is "Failed" or "Cancelled" ? snapshot.State : null;
        var waitReason = snapshot.CollectionWaitReason ?? (snapshot.State == "Queued" && !claimed ? "AwaitingAssignment" : null);
        if (waitReason == "WaitingForWorker" && completedPages > 0)
        {
            waitReason = null;
        }
        return CollectionStages("CollectingGuards", claimed, published, failure, waitReason, snapshot.Error, snapshot.CreatedAtUtc,
            snapshot.CollectionStartedAtUtc, snapshot.PublishingStartedAtUtc, snapshot.PublishedAtUtc, snapshot.FinishedAtUtc,
            metrics, progress);
    }

    private static List<TaskStageSummary> CollectionStages(string stageId, bool claimed, bool published, string? failure,
        string? waitReason, string? error, DateTime createdAt, DateTime? collectionStart, DateTime? publishingStart,
        DateTime? publishedAt, DateTime? finishedAt, IReadOnlyList<TaskMetric> metrics, double? progress)
    {
        var publicationReached = published || publishingStart.HasValue;
        var preparationState = claimed ? "Completed" : failure ?? "Waiting";
        var collectionState = (claimed, publicationReached, failure, waitReason) switch
        {
            (_, true, _, _) => "Completed",
            (false, _, not null, _) => "Skipped",
            (false, _, _, _) => "Pending",
            (_, _, string stopped, _) => stopped,
            (_, _, _, not null) when !IsRequestDelay(waitReason) => "Waiting",
            _ => "Running"
        };
        var publicationState = (published, publicationReached, failure) switch
        {
            (true, _, _) => "Completed",
            (_, true, _) => failure ?? "Running",
            (_, _, not null) => "Skipped",
            _ => "Pending"
        };
        return
        [
            Stage("Preparing", preparationState, createdAt == default ? null : createdAt, claimed ? collectionStart : finishedAt,
                preparationState == "Waiting" ? waitReason : null, error),
            Stage(stageId, collectionState, collectionStart,
                publicationReached ? publishingStart : claimed && failure is not null ? finishedAt : null,
                collectionState == "Waiting" ? waitReason : null, error, metrics, progress),
            Stage("Publishing", publicationState, publishingStart, published ? publishedAt : publicationReached && failure is not null ? finishedAt : null,
                null, error)
        ];
    }

    private static List<TaskMetric> DirectoryCounts(PlatformCollectionJob job)
    {
        List<TaskMetric> metrics = [];
        AddCount(metrics, "expectedVideos", job.TotalCount);
        if (job.TotalCount.HasValue || job.ItemCount > 0 || job.DirectoryComplete)
        {
            metrics.Add(new("directoryVideos", job.ItemCount));
        }
        AddCount(metrics, "completedPages", job.DirectoryComplete ? job.Page : job.Page > 1 ? job.Page - 1 : null);
        return metrics;
    }

    private static TaskStageSummary VideoStatisticsStage(PlatformCollectionJob job, bool published, string? failure,
        PlatformVideoStatisticsTaskSummary? statistics)
    {
        const string STAGE = "CollectingVideoStatistics";
        if (!published)
        {
            return Stage(STAGE, failure is null ? "Pending" : "Skipped");
        }
        if (job.StatisticsDispatchCancelledAtUtc is { } dispatchCancelledAt && job.ItemCount > (statistics?.Total ?? 0))
        {
            var observed = statistics ?? new(0, 0, 0, 0, 0, 0, 0);
            statistics = observed with
            {
                Total = job.ItemCount, Cancelled = observed.Cancelled + job.ItemCount - observed.Total,
                FinishedAtUtc = observed.FinishedAtUtc > dispatchCancelledAt ? observed.FinishedAtUtc : dispatchCancelledAt
            };
        }
        var dispatchPending = !job.ArchiveDataPurged && job.StatisticsDispatchCancelledAtUtc is null && job.ItemCount > 0 && (job.StatisticsBatchId is not null ||
            !job.AutomaticStatisticsSkipped && job.PublishedAtUtc.HasValue && job.StatisticsScheduledAtUtc is null);
        if (statistics is null || statistics.Total == 0)
        {
            return Stage(STAGE, dispatchPending ? "Waiting" : "Skipped");
        }
        var state = statistics switch
        {
            { Running: > 0 } => "Running",
            { Queued: > 0 } => QueuedStageState(statistics),
            _ when dispatchPending => "Waiting",
            { Completed: > 0, Failed: > 0 } or { Completed: > 0, Cancelled: > 0 } => "Partial",
            { Failed: > 0 } => "Failed",
            { Cancelled: > 0 } => "Cancelled",
            { Completed: > 0 } => "Completed",
            _ => "Skipped"
        };
        var processed = statistics.Completed + statistics.Failed + statistics.Cancelled + statistics.Skipped;
        List<TaskMetric> metrics =
        [
            new("totalVideos", statistics.Total), new("processedVideos", processed), new("successfulVideos", statistics.Completed),
            new("failedVideos", statistics.Failed), new("cancelledVideos", statistics.Cancelled)
        ];
        if (statistics.Skipped > 0)
        {
            metrics.Add(new("skippedVideos", statistics.Skipped));
        }
        return Stage(STAGE, state, statistics.StartedAtUtc, state is "Waiting" or "Running" ? null : statistics.FinishedAtUtc,
            BatchSubstate(state, statistics), statistics.Error, metrics, Progress(processed, statistics.Total));
    }

    private static TaskStageSummary CommentStage(string id, PlatformVideoStatisticsTaskSummary? work, bool discovering, string? failure)
    {
        if (work is null || work.Total == 0)
        {
            return Stage(id, discovering && failure is null ? "Pending" : "Skipped");
        }
        var processed = work.Completed + work.Failed + work.Cancelled + work.Skipped;
        var state = work switch
        {
            { Running: > 0 } => "Running",
            { Queued: > 0 } => QueuedStageState(work),
            _ when discovering => "Running",
            { Completed: > 0, Failed: > 0 } or { Completed: > 0, Cancelled: > 0 } => "Partial",
            { Failed: > 0 } => "Failed",
            { Cancelled: > 0 } => "Cancelled",
            { Completed: > 0 } => "Completed",
            _ => "Skipped"
        };
        List<TaskMetric> metrics = [new("completedPages", work.CompletedPages), new("collectedComments", work.CollectedComments)];
        if (id == "CollectingVideoReplies")
        {
            metrics.Add(new("completedThreads", work.Completed + work.Skipped));
            metrics.Add(new("expectedThreads", work.Total));
            if (work.Skipped > 0)
            {
                metrics.Add(new("skippedThreads", work.Skipped));
            }
        }
        return Stage(id, state, work.StartedAtUtc, state is "Running" or "Waiting" ? null : work.FinishedAtUtc,
            BatchSubstate(state, work), work.Error, metrics, Progress(processed, work.Total));
    }

    internal static bool IsRequestDelay(string? reason) => reason is "RequestInterval" or "RateLimited" or "PlatformCooldown";

    private static string QueuedStageState(PlatformVideoStatisticsTaskSummary work)
    {
        var started = work.StartedAtUtc.HasValue || work.CompletedPages > 0 || work.Completed > 0;
        return started && (work.WaitReason is null || IsRequestDelay(work.WaitReason)) ? "Running" : "Waiting";
    }

    private static string? BatchSubstate(string state, PlatformVideoStatisticsTaskSummary work) =>
        state == "Waiting" ? work.WaitReason ?? "AwaitingAssignment" : null;

    private static TaskStageSummary Stage(string id, string state, DateTime? start = null, DateTime? finish = null,
        string? substate = null, string? error = null, IReadOnlyList<TaskMetric>? metrics = null, double? progress = null) => new()
    {
        Id = id, State = state, Substate = substate, StartedAtUtc = start, FinishedAtUtc = finish,
        ElapsedMs = start.HasValue && finish >= start ? (finish - start)?.TotalMilliseconds : null,
        Progress = state == "Completed" ? 100 : progress, Error = state is "Failed" or "Partial" ? error : null, Metrics = metrics ?? []
    };

    private static double Progress(long completed, long total) => Math.Clamp(completed * 100d / total, 0, 100);

    private static void AddCount(List<TaskMetric> metrics, string key, long? count)
    {
        if (count is { } value)
        {
            metrics.Add(new(key, value));
        }
    }
}
