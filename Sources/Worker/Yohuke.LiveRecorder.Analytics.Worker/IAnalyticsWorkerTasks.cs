using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker;

internal interface IAnalyticsWorkerTasks
{
    int ExecutionVersion { get; }
    List<WorkerJobProgress> Snapshot();
    void Configure(WorkerConfiguration configuration);
    Task ApplyAsync(WorkerState state, CancellationToken cancellationToken);
    Task WaitForNextHeartbeatAsync(TimeSpan interval, CancellationToken cancellationToken);
    Task StopAsync();
}
