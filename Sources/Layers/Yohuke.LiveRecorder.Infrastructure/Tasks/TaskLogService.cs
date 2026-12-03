using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Tasks;

/// <summary>在任务视图权限内查询指定执行阶段的技术日志。</summary>
public sealed class TaskLogService(TaskHistoryService history, TranscodeWorkerLogStore logs, IMongoContext context, TaskEventLogStore events,
    TaskLogRetentionPolicy retention)
{
    /// <summary>仅向管理员提供已关联到可见任务和当前执行代次的日志。</summary>
    public async Task<TranscodeWorkerLogPage> ReadAsync(string kind, string id, string? stage, long? after, int take,
        TaskHistoryViewer viewer, bool administration, CancellationToken cancellationToken, int? attempt = null)
    {
        if (!viewer.IsAdmin)
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        if (after is < 0 or > TranscodeWorkerLogStore.MAX_CURSOR || take is < 1 or > 500 || stage?.Length > 128 || attempt is < 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var task = await history.GetAsync(kind, id, viewer, administration, cancellationToken);
        if (attempt.HasValue && attempt != task.Attempt)
        {
            throw new InfrastructureException(MessageCode.JOB_STATE_CHANGED, 409);
        }
        if (stage is { Length: > 0 } && !task.Stages.Any(value => value.Id == stage))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var workerId = task.WorkerId;
        var logAttempt = kind == "recording" || task.Attempt == 0 ? (int?)null : task.Attempt;
        if (kind == "transcode")
        {
            var job = await context.Collection<TranscodeJob>("transcodeJobs").Find(value => value.Id == id).FirstOrDefaultAsync(cancellationToken);
            workerId ??= job?.ResumeWorkerId;
            if (stage == "Processing" && job is not null && job.Stages.All(value => value.State == "Pending")
                && job.Stage is "Completed" or "Failed" or "Cancelled" or "WaitingForWorker" or "")
            {
                stage = null;
            }
        }
        else if (kind == "media")
        {
            var job = await context.Collection<MediaJob>("jobs").Find(value => value.Id == id).FirstOrDefaultAsync(cancellationToken);
            workerId = job?.RemoteWorkerId ?? job?.ResumeWorkerId ?? "local";
            if (stage == "Processing" && job is not null && job.Stages.All(value => value.State == "Pending"))
            {
                stage = null;
            }
        }
        else if (kind == "ai" && task.Type == AiJobPurposes.AUDIENCE_PREFERENCES
            && await context.Collection<AiAnalysisJob>("ai_analysis_jobs").Find(value =>
                value.Id == id && value.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && value.AudienceCoordinator
                && value.AudienceParentId == null).AnyAsync(cancellationToken))
        {
            workerId = TaskEventLogStore.LOCAL_WORKER_ID;
        }
        else if (kind == "platformCollection" && stage == PlatformCollectionAssignment.VIDEO_DIRECTORY_STAGE)
        {
            workerId = await context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION)
                .Find(row => row.Id == id && row.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY)
                .Project(row => row.WorkerId).FirstOrDefaultAsync(cancellationToken);
            logAttempt = null;
        }
        else if (kind == "platformCollection" && stage is "CollectingVideoComments" or "CollectingVideoReplies")
        {
            var jobs = context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
            var parent = await jobs.Find(row => row.Id == id).FirstOrDefaultAsync(cancellationToken);
            var batch = parent?.StatisticsBatchId ?? parent?.LastStatisticsBatchId;
            var childKind = stage == "CollectingVideoComments" ? PlatformCollectionAssignment.VIDEO_COMMENTS : PlatformCollectionAssignment.VIDEO_REPLIES;
            workerId = await jobs.Find(row => row.DirectoryJobId == id && row.StatisticsBatchId == batch &&
                    row.Kind == childKind && row.WorkerId != null)
                .SortByDescending(row => row.RequestStartedAtUtc).ThenByDescending(row => row.Id)
                .Project(row => row.WorkerId).FirstOrDefaultAsync(cancellationToken);
            logAttempt = null;
        }
        if (string.IsNullOrWhiteSpace(workerId))
        {
            return new();
        }
        if (kind == "recording" && stage is null or "Capturing")
        {
            await RestoreRecordingDiagnosticAsync(workerId, id, cancellationToken);
        }
        return await logs.ReadTaskAsync(workerId, id, logAttempt, stage, after, take, cancellationToken);
    }

    private async Task RestoreRecordingDiagnosticAsync(string workerId, string sessionId, CancellationToken cancellationToken)
    {
        var session = await context.Collection<BroadcastSession>("sessions").Find(value => value.Id == sessionId).FirstOrDefaultAsync(cancellationToken);
        if (session?.EndedAtUtc is null || session.ErrorCode is not { Length: > 0 } code)
        {
            return;
        }
        var timestamp = session.EndedAtUtc.Value;
        if (timestamp == default || !await retention.MayImportSnapshotAsync(timestamp, cancellationToken))
        {
            return;
        }
        var timeout = code == nameof(MessageCode.RECORDING_STREAM_TIMEOUT);
        var message = timeout
            ? "Archived session snapshot: recording ended after the configured interval without valid media; room monitoring continued."
                + (session.ErrorArguments.Count > 0 ? " Interval (minutes): " + session.ErrorArguments[0] + "." : "")
            : "Archived session snapshot: " + code + ". " + (session.Error ?? "");
        await events.WriteRecordingAsync(workerId, sessionId, "Capturing", timeout ? "Information" : "Warning", message,
            timestamp, "recording-snapshot:" + sessionId + ":" + code + ":" + timestamp.Ticks, "SessionSnapshot", cancellationToken);
    }
}
