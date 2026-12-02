using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>运营报告所展示的粉丝牌采集执行状态。</summary>
public record OperationsMedalJobProgress(string Id, string Kind, string State, string? WorkerId,
    bool WaitingForWorker, string? ExecutingWorkerId, DateTime CreatedAtUtc, DateTime? FinishedAtUtc,
    int Total, int Processed, int Succeeded, int Hidden, int Failed, string? Error, IReadOnlyList<TaskStageSummary> Stages)
{
    internal OperationsMedalJobProgress(AudienceMedalJob job) : this(job.Id, job.Kind, job.State,
        job.WorkerId, job.WaitingForWorker, job.ExecutingWorkerId, job.CreatedAtUtc, job.FinishedAtUtc,
        job.Total, job.Processed, job.Succeeded, job.Hidden, job.Failed, job.Error, AudienceMedalStages.Summarize(job))
    {
    }
}
