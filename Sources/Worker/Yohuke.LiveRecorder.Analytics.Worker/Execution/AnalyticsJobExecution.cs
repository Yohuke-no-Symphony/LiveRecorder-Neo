using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;
using Yohuke.LiveRecorder.Worker.Common.Stages;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AnalyticsJobExecution : IDisposable
{
    private static readonly WorkerStageDefinition[] IndexStages =
    [
        new("Preparing", 0, 0.05), new("Downloading", 0.05, 0.35), new("Indexing", 0.35, 0.75),
        new("Uploading", 0.75, 0.98), new("Reporting", 0.98, 1)
    ];
    private static readonly WorkerStageDefinition[] ReportStages =
    [
        new("Preparing", 0, 0.05), new("Aggregating", 0.05, 0.75), new("Uploading", 0.75, 0.98), new("Reporting", 0.98, 1)
    ];
    private readonly CancellationTokenSource cancellation;
    private readonly WorkerStageDefinition[] definitions;
    private readonly AnalyticsStageContext stages;
    private WorkerJobProgress progress;

    internal AnalyticsJobExecution(OperationsAnalyticsAssignment assignment, CancellationToken lifetime)
    {
        Assignment = assignment;
        Lease = new() { JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken };
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Renew(90);
        definitions = assignment.Kind == OperationsAnalyticsAssignment.BUILD_REPORT ? ReportStages : IndexStages;
        stages = new(Publish);
        stages.Initialize(definitions);
        progress = new()
        {
            JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken,
            Stage = definitions[0].Id, Stages = stages.Snapshot().ToList()
        };
    }

    internal OperationsAnalyticsAssignment Assignment { get; }
    internal WorkerTransferLease Lease { get; }
    internal CancellationToken Token => cancellation.Token;
    internal Task Task { get; set; } = Task.CompletedTask;

    internal void Renew(int seconds) => cancellation.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, seconds)));
    internal Task CancelAsync() => cancellation.CancelAsync();

    internal WorkerJobProgress Snapshot()
    {
        stages.Pulse();
        return Volatile.Read(ref progress);
    }

    internal void StartStage(string id) => stages.Begin(definitions.Single(definition => definition.Id == id));

    internal void ReportStage(double percent, string? substate = null) => stages.Report(percent, substate: substate);

    internal void FinishStage() => stages.End("Completed");

    internal bool IsTransferStage()
    {
        var snapshot = Volatile.Read(ref progress);
        return snapshot.Stage is "Preparing" or "Downloading" or "Uploading" or "Reporting"
            || snapshot.Stage == "Aggregating" && snapshot.Stages.Any(stage => stage.Id == snapshot.Stage && stage.Substate == "Downloading");
    }

    internal List<WorkerStageSnapshot> FailStage(string errorCode)
    {
        if (Volatile.Read(ref progress).Stages.Any(stage => stage.State == "Running"))
        {
            stages.End("Failed");
        }
        return stages.Snapshot().Select(stage => stage.State == "Failed" ? stage with { ErrorCode = errorCode } : stage).ToList();
    }

    private void Publish(WorkerStageDefinition definition, WorkerStageSnapshot stage, IReadOnlyList<WorkerStageSnapshot> snapshots)
    {
        var previous = Volatile.Read(ref progress);
        var position = Array.IndexOf(definitions, definition);
        var value = definition.StartProgress + (definition.EndProgress - definition.StartProgress) * stage.Progress / 100;
        Volatile.Write(ref progress, previous with
        {
            Stage = stage.Id,
            Progress = Math.Max(previous.Progress, value),
            Stages = snapshots.Select((item, index) => index < position && item.State == "Pending"
                ? item with { State = "Skipped" } : item).ToList()
        });
    }

    public void Dispose() => cancellation.Dispose();
}
