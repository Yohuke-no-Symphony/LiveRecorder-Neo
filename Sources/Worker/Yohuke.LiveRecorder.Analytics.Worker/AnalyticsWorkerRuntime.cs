using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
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

internal sealed class AnalyticsWorkerRuntime(WorkerSettingsStore settings, Action<string> log)
{
    private readonly Dictionary<(string JobId, int Attempt), AnalyticsJobExecution> jobs = [];
    private readonly WorkerLogBuffer logs = new();
    private readonly WorkerCapabilities capabilities = new()
    {
        OperatingSystem = RuntimeInformation.OSDescription,
        Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        AnalyticsExecutionVersion = OperationsAnalyticsAssignment.EXECUTION_VERSION
    };
    private AnalyticsWorkerConfiguration configuration = new();
    private int appliedRevision = -1;
    private string? configurationError;

    internal async Task RunAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var options = settings.Current.Worker;
        using var workspace = new AnalyticsWorkspace(WorkerContentFingerprint.Create(new { options.ApiBaseUrl, options.WorkerId }),
            message => Log(message, "Warning"));
        using var transport = new AnalyticsExecutionTransport(options);
        var index = new AnalyticsIndexExecution(transport, workspace);
        var report = new AnalyticsReportExecution(transport, workspace);
        var backoff = 1;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                try
                {
                    await using var control = await WorkerControlClient.ConnectAsync(options, lifetime.Token);
                    var welcome = await control.ExchangeAsync<WorkerHello, WorkerWelcome>("Hello", "Welcome", new()
                    {
                        Kind = "Analytics", WorkerId = options.WorkerId, Secret = options.Secret, Capabilities = capabilities
                    }, lifetime.Token);
                    await ApplyConfigurationAsync(welcome.Configuration, welcome.ConfigurationRevision, workspace, lifetime.Token);
                    backoff = 1;
                    Log("Connected to the analytics coordinator.");
                    while (!lifetime.IsCancellationRequested)
                    {
                        CollectFinished();
                        var active = jobs.Values.Where(job => !job.Token.IsCancellationRequested).ToList();
                        var state = await control.ExchangeAsync<WorkerHeartbeat, WorkerState>("Heartbeat", "State", new()
                        {
                            AppliedConfigurationRevision = appliedRevision,
                            ConfigurationError = configurationError,
                            Capabilities = capabilities,
                            Jobs = active.Select(job => job.Snapshot()).ToList(),
                            Telemetry = new() { RunningCpu = active.Count, FreeBytes = FreeBytes(workspace) },
                            LogBatch = welcome.LogProtocolVersion >= 1 ? logs.GetBatch() : null
                        }, lifetime.Token);
                        logs.Acknowledge(state.LogAcknowledgement);
                        await ApplyConfigurationAsync(state.Configuration, state.ConfigurationRevision, workspace, lifetime.Token);
                        await ApplyLeasesAsync(state.Leases);
                        CollectFinished();
                        foreach (var assignment in state.AnalyticsAssignments)
                        {
                            var key = (assignment.JobId, assignment.Attempt);
                            if (!jobs.ContainsKey(key))
                            {
                                Start(assignment, assignment.Kind switch
                                {
                                    OperationsAnalyticsAssignment.INDEX_SESSION => index.RunAsync,
                                    OperationsAnalyticsAssignment.BUILD_REPORT => report.RunAsync,
                                    _ => static (_, _) => Task.FromException(new InvalidDataException("Unsupported analytics task kind."))
                                }, transport, lifetime.Token);
                            }
                        }
                        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(welcome.HeartbeatSeconds, 1, 10)), lifetime.Token);
                    }
                }
                catch (Exception error) when (!lifetime.IsCancellationRequested
                    && error is IOException or SocketException or AuthenticationException or OperationCanceledException)
                {
                    Log("Analytics control connection interrupted (" + error.GetType().Name + "). Reconnecting.", "Warning");
                    await Task.Delay(TimeSpan.FromSeconds(backoff), lifetime.Token);
                    backoff = Math.Min(backoff * 2, 30);
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            try
            {
                await Task.WhenAll(jobs.Values.Select(job => job.Task));
            }
            finally
            {
                foreach (var job in jobs.Values)
                {
                    job.Dispose();
                }
            }
        }
    }

    private async Task ApplyConfigurationAsync(WorkerConfiguration value, int revision, AnalyticsWorkspace workspace, CancellationToken cancellationToken)
    {
        await settings.SaveRemoteConfigurationAsync(value, revision, cancellationToken);
        if (appliedRevision == revision && configurationError is null)
        {
            return;
        }
        try
        {
            WorkerConfigurationValidation.Validate(value, "Analytics");
            _ = workspace.FreeBytes(value.TempDirectory);
            configuration = WorkerConfigurationProjection.ToAnalytics(value);
            appliedRevision = revision;
            configurationError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            configurationError = "Analytics workspace is unavailable (" + error.GetType().Name + ").";
        }
    }

    private long FreeBytes(AnalyticsWorkspace workspace)
    {
        if (configurationError is not null)
        {
            return 0;
        }
        try
        {
            return workspace.FreeBytes(configuration.TempDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            configurationError = "Analytics workspace is unavailable (" + error.GetType().Name + ").";
            return 0;
        }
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
        var canStart = configurationError is null && jobs.Values.Count(value => !value.Token.IsCancellationRequested) < limits.MaxConcurrentJobs;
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
