using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Execution;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker;

internal sealed class AnalyticsNodeRuntime(WorkerConnectionOptions options, WorkerSettingsStore settings, IAnalyticsWorkerTasks analytics,
    AnalyticsWorkspace workspace, WorkerLogBuffer logs, Action<string> log)
{
    private readonly WorkerCapabilities capabilities = new()
    {
        OperatingSystem = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        AnalyticsExecutionVersion = analytics.ExecutionVersion, AudienceMedalExecutionVersion = AudienceMedalAssignment.EXECUTION_VERSION,
        GuardRosterExecutionVersion = GuardRosterAssignment.EXECUTION_VERSION,
        PlatformCollectionExecutionVersion = PlatformCollectionAssignment.EXECUTION_VERSION,
        PlatformFollowerExecutionVersion = PlatformCollectionAssignment.EXECUTION_VERSION,
        PlatformVideoExecutionVersion = PlatformCollectionAssignment.EXECUTION_VERSION,
        PlatformCommentExecutionVersion = PlatformCollectionAssignment.COMMENT_EXECUTION_VERSION,
        ParallelPlatformCollectionVersion = PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION,
        ToolVersion = typeof(AnalyticsNodeRuntime).Assembly.GetName().Version?.ToString() ?? "1"
    };
    private int appliedRevision = -1;
    private string? configurationError;

    internal async Task RunAsync(CancellationToken stopping)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var delay = 1;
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
                    await ConfigureAsync(welcome.Configuration, welcome.ConfigurationRevision, lifetime.Token);
                    delay = 1;
                    while (!lifetime.IsCancellationRequested)
                    {
                        var active = analytics.Snapshot();
                        var state = await control.ExchangeAsync<WorkerHeartbeat, WorkerState>("Heartbeat", "State", new()
                        {
                            AppliedConfigurationRevision = appliedRevision, ConfigurationError = configurationError, Jobs = active,
                            Capabilities = capabilities, Telemetry = new() { RunningCpu = active.Count,
                                FreeBytes = configurationError is null ? workspace.FreeBytes(settings.Current.Configuration.TempDirectory) : 0 },
                            LogBatch = welcome.LogProtocolVersion >= 1 ? logs.GetBatch() : null
                        }, lifetime.Token);
                        logs.Acknowledge(state.LogAcknowledgement);
                        await ConfigureAsync(state.Configuration, state.ConfigurationRevision, lifetime.Token);
                        await analytics.ApplyAsync(state, lifetime.Token);
                        await analytics.WaitForNextHeartbeatAsync(TimeSpan.FromSeconds(Math.Clamp(welcome.HeartbeatSeconds, 1, 10)), lifetime.Token);
                    }
                }
                catch (WorkerAuthenticationException)
                {
                    throw;
                }
                catch (Exception error) when (!lifetime.IsCancellationRequested && error is IOException or SocketException or AuthenticationException or OperationCanceledException)
                {
                    var message = "Analytics control connection interrupted (" + error.GetType().Name + ").";
                    log(message);
                    logs.Append(new() { Level = "Warning", Source = "Worker", Message = message });
                    await Task.Delay(TimeSpan.FromSeconds(delay), lifetime.Token);
                    delay = Math.Min(30, delay * 2);
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            await analytics.StopAsync();
        }
    }

    private async Task ConfigureAsync(WorkerConfiguration configuration, int revision, CancellationToken ct)
    {
        if (appliedRevision == revision && configurationError is null)
        {
            return;
        }
        await settings.SaveRemoteConfigurationAsync(configuration, revision, ct);
        try
        {
            analytics.Configure(configuration);
            appliedRevision = revision;
            configurationError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            configurationError = "Analytics workspace configuration is unavailable (" + error.GetType().Name + ").";
        }
    }
}
