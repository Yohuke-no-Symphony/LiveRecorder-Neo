using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AnalyticsJobExecution : IDisposable
{
    private readonly CancellationTokenSource cancellation;
    private WorkerJobProgress progress;

    internal AnalyticsJobExecution(OperationsAnalyticsAssignment assignment, CancellationToken lifetime)
    {
        Assignment = assignment;
        Lease = new() { JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken };
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Renew(90);
        progress = new() { JobId = assignment.JobId, Attempt = assignment.Attempt, LeaseToken = assignment.LeaseToken };
    }

    internal OperationsAnalyticsAssignment Assignment { get; }
    internal WorkerTransferLease Lease { get; }
    internal CancellationToken Token => cancellation.Token;
    internal Task Task { get; set; } = Task.CompletedTask;

    internal void Renew(int seconds) => cancellation.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, seconds)));
    internal Task CancelAsync() => cancellation.CancelAsync();
    internal WorkerJobProgress Snapshot() => Volatile.Read(ref progress);

    internal void Report(string stage, double percent) => Volatile.Write(ref progress, Snapshot() with { Stage = stage, Progress = percent });

    public void Dispose() => cancellation.Dispose();
}
