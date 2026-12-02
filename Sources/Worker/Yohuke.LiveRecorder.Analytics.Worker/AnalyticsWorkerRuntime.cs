using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Execution;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;
using Yohuke.LiveRecorder.Worker.Common.Storage;

namespace Yohuke.LiveRecorder.Analytics.Worker;

internal sealed class AnalyticsWorkerRuntime(Action<string> log, WorkerLogBuffer logs, AnalyticsWorkspace workspace,
    AnalyticsExecutionTransport transport, AudienceMedalSampling medals) : IAnalyticsWorkerTasks
{
    private readonly Dictionary<(string JobId, int Attempt), AnalyticsJobExecution> jobs = [];
    private readonly AnalyticsIndexExecution index = new(transport, workspace);
    private readonly AnalyticsReportExecution report = new(transport, workspace);
    private AnalyticsWorkerConfiguration configuration = new();
    private Task<bool>? medalTask;

    public int ExecutionVersion => OperationsAnalyticsAssignment.EXECUTION_VERSION;

    public void Configure(WorkerConfiguration value)
    {
        WorkerConfigurationValidation.Validate(value, "Analytics");
        _ = workspace.FreeBytes(value.TempDirectory);
        configuration = WorkerConfigurationProjection.ToAnalytics(value);
    }

    public List<WorkerJobProgress> Snapshot()
    {
        CollectFinished();
        return jobs.Values.Where(job => !job.Token.IsCancellationRequested).Select(job => job.Snapshot()).ToList();
    }

    public async Task ApplyAsync(WorkerState state, CancellationToken cancellationToken)
    {
        await ApplyLeasesAsync(state.Leases);
        CollectFinished();
        foreach (var assignment in state.AnalyticsAssignments)
        {
            if (!jobs.ContainsKey((assignment.JobId, assignment.Attempt)))
            {
                Start(assignment, assignment.Kind switch
                {
                    OperationsAnalyticsAssignment.INDEX_SESSION => index.RunAsync,
                    OperationsAnalyticsAssignment.BUILD_REPORT => report.RunAsync,
                    _ => static (_, _) => Task.FromException(new InvalidDataException("Unsupported analytics task kind."))
                }, transport, cancellationToken);
            }
        }
    }

    public async Task WaitForNextHeartbeatAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        var heartbeat = Task.Delay(interval, cancellationToken);
        if (medalTask?.IsCompletedSuccessfully == true)
        {
            medalTask = null;
        }
        while (!heartbeat.IsCompleted)
        {
            medalTask ??= SampleMedalAsync(cancellationToken);
            if (await Task.WhenAny(heartbeat, medalTask) == heartbeat)
            {
                break;
            }
            var continueSampling = await medalTask;
            medalTask = null;
            if (!continueSampling)
            {
                break;
            }
        }
        await heartbeat;
    }

    public async Task StopAsync()
    {
        try
        {
            await Task.WhenAll(jobs.Values.Select(job => job.Task).Append(medalTask ?? Task.CompletedTask));
        }
        finally
        {
            foreach (var job in jobs.Values)
            {
                job.Dispose();
            }
        }
    }

    private async Task<bool> SampleMedalAsync(CancellationToken ct)
    {
        try
        {
            var delay = await medals.RunOnceAsync(ct);
            if (delay.HasValue)
            {
                await Task.Delay(delay.Value, ct);
                return true;
            }
        }
        catch (WorkerLeaseLostException)
        {
            // The coordinator can revoke a sample when the account or assigned worker changes.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown cancels processing and the coordinator reclaims the lease.
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException
            or System.Text.Json.JsonException or FormatException)
        {
            Log("Medal sampling was interrupted (" + error.GetType().Name + ").", "Warning");
        }
        return false;
    }

    private async Task ApplyLeasesAsync(IReadOnlyList<WorkerLeaseStatus> leases)
    {
        foreach (var lease in leases)
        {
            if (!jobs.TryGetValue((lease.JobId, lease.Attempt), out var job))
            {
                continue;
            }
            if (lease.Accepted)
            {
                job.Renew(lease.LeaseSeconds);
            }
            else
            {
                await job.CancelAsync();
            }
        }
    }

    private void Start(OperationsAnalyticsAssignment assignment, Func<AnalyticsJobExecution, AnalyticsWorkerConfiguration, Task> execute,
        AnalyticsExecutionTransport transport,
        CancellationToken stoppingToken)
    {
        var job = new AnalyticsJobExecution(assignment, stoppingToken);
        var limits = configuration;
        var canStart = jobs.Values.Count(value => !value.Token.IsCancellationRequested) < limits.MaxConcurrentJobs;
        jobs.Add((assignment.JobId, assignment.Attempt), job);
        job.Task = canStart
            ? Task.Run(() => ExecuteAsync(job, limits, execute, transport), CancellationToken.None)
            : ReportFailureAsync(job, transport, "Queued", "WorkerCapacityUnavailable");
    }

    private async Task ExecuteAsync(AnalyticsJobExecution job, AnalyticsWorkerConfiguration limits,
        Func<AnalyticsJobExecution, AnalyticsWorkerConfiguration, Task> execute,
        AnalyticsExecutionTransport transport)
    {
        try
        {
            await execute(job, limits);
            Log("The coordinator accepted the analysis result.", job: job);
        }
        catch (WorkerLeaseLostException)
        {
            Log("The analysis task no longer has a current lease.", "Information", job);
        }
        catch (OperationCanceledException) when (job.Token.IsCancellationRequested)
        {
            Log("The analysis task stopped after cancellation or lease expiry.", "Information", job);
        }
        catch (AnalyticsWorkspaceCapacityException)
        {
            Log("The analysis workspace has insufficient capacity for this task.", "Warning", job);
            await ReportFailureAsync(job, transport, "Queued", "WorkerCapacityUnavailable");
        }
        catch (Exception error) when (WorkerTransferClient.CanRetry(error) && job.IsTransferStage())
        {
            Log("The analysis transfer could not finish (" + error.GetType().Name + "). The lease will expire for reassignment.", "Warning", job);
        }
        catch (Exception error)
        {
            Log("The analysis task failed (" + error.GetType().Name + ").", "Error", job);
            var errorCode = error is IOException or UnauthorizedAccessException
                ? "OPERATIONS_ANALYTICS_WORKER_STORAGE" : "OPERATIONS_ANALYTICS_WORKER_FAILED";
            await ReportFailureAsync(job, transport, "Failed", errorCode);
        }
    }

    private async Task ReportFailureAsync(AnalyticsJobExecution job, AnalyticsExecutionTransport transport, string state, string errorCode)
    {
        try
        {
            await transport.FinishAsync(job.Lease, new()
            {
                State = state, ErrorCode = errorCode, Stages = state == "Failed" ? job.FailStage(errorCode) : []
            }, job.Token);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException)
        {
            Log("The analysis task state could not be confirmed (" + error.GetType().Name + ").", "Warning", job);
        }
    }

    private void CollectFinished()
    {
        foreach (var (key, job) in jobs.ToArray())
        {
            if (!job.Task.IsCompleted)
            {
                continue;
            }
            if (job.Task.Exception is not null)
            {
                Log("The analysis task stopped before it could report a final state.", "Error", job);
            }
            jobs.Remove(key);
            job.Dispose();
        }
    }

    private void Log(string message, string level = "Information", AnalyticsJobExecution? job = null)
    {
        log(message);
        logs.Append(new()
        {
            Level = level, Message = message, JobId = job?.Assignment.JobId,
            Attempt = job?.Assignment.Attempt, Stage = job?.Snapshot().Stage
        });
    }
}
