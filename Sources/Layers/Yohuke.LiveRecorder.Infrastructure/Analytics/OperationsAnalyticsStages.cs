using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsStages
{
    internal static IReadOnlyList<WorkerStageSnapshot> Initial(string kind, string state, string? stage) =>
        state == "Running" && stage == "Preparing"
            ? OperationsAnalyticsAssignment.GetStageDefinitions(kind).Select(definition => new WorkerStageSnapshot { Id = definition.Id }).ToArray()
            : [];

    internal static List<WorkerStageSnapshot> ReadCompletion(IReadOnlyList<OperationsAnalyticsStage>? stages)
    {
        if (stages is not { Count: > 0 and <= 32 } || stages.Any(stage => stage is null))
        {
            return [];
        }
        return WorkerStageSnapshotPolicy.Normalize("Analytics", stages.Select(stage => new WorkerStageSnapshot
        {
            Id = stage.Id, State = stage.State, Progress = stage.Progress, StartedAtUtc = stage.StartedAtUtc,
            FinishedAtUtc = stage.FinishedAtUtc, ElapsedMs = stage.ElapsedMs, ErrorCode = stage.ErrorCode
        }).ToArray());
    }

    internal static List<WorkerStageSnapshot> Close(IReadOnlyList<WorkerStageSnapshot> stages, string state, DateTime now,
        string? errorCode = null, double reportingElapsedMs = 0) =>
        stages.Select(stage => stage.State switch
        {
            "Pending" => stage with { State = "Skipped" },
            "Running" or "Waiting" => stage with
            {
                State = state, Progress = state == "Completed" ? 100 : stage.Progress, FinishedAtUtc = now,
                ElapsedMs = stage.ElapsedMs + (stage.Id == "Reporting" ? reportingElapsedMs : 0),
                ErrorCode = errorCode ?? stage.ErrorCode
            },
            _ => stage
        }).ToList();

    internal static IReadOnlyList<OperationsAnalyticsStage>? Public(OperationsAnalyticsJob job)
    {
        var stages = job.Stages.Count > 0 ? job.Stages : Initial(job.Kind, job.State, job.Stage);
        return stages.Count == 0 ? null : stages.Select(stage => new OperationsAnalyticsStage(stage.Id, stage.State, stage.Progress,
            stage.StartedAtUtc, stage.FinishedAtUtc, stage.ElapsedMs, stage.ErrorCode)).ToArray();
    }
}
