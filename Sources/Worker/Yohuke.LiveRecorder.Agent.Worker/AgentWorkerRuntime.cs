using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Execution;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Agent.Worker;

internal sealed class AgentWorkerRuntime(WorkerSettingsStore settings, Action<string> log,
    Func<HttpMessageHandler>? providerHandlerFactory = null, Func<HttpMessageHandler>? apiHandlerFactory = null)
{
    private readonly WorkerLogBuffer logs = new();
    private readonly Dictionary<string, Task> active = new(StringComparer.Ordinal);
    private AgentWorkerWorkspace? workspace;
    private int applied = -1;
    private string? configurationError;
    private bool waitingForConfiguration;

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var options = settings.Current.Worker;
        using var markers = new AgentLiveMarkerTasks(settings, logs, log, apiHandlerFactory, providerHandlerFactory);
        using var poller = AgentWorkerHttpClient.Create(options);
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                try
                {
                    await using var control = await WorkerControlClient.ConnectAsync(options, lifetime.Token);
                    var welcome = await control.ExchangeAsync<WorkerHello, WorkerWelcome>("Hello", "Welcome",
                        new() { Kind = "Agent", WorkerId = options.WorkerId, Secret = options.Secret }, lifetime.Token);
                    await ConfigureAsync(welcome.Configuration, welcome.ConfigurationRevision, markers, lifetime.Token);
                    while (!lifetime.IsCancellationRequested)
                    {
                        foreach (var id in active.Where(pair => pair.Value.IsCompleted).Select(pair => pair.Key).ToArray())
                        {
                            active.Remove(id);
                        }
                        var free = workspace is null ? 0 : new DriveInfo(workspace.Root).AvailableFreeSpace;
                        var heartbeat = new WorkerHeartbeat()
                        {
                            Capabilities = new()
                            {
                                OperatingSystem = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                                AiExecutionVersion = workspace is null || waitingForConfiguration || !markers.Ready ? 0 : 1,
                                AgentExecutionVersion = workspace is null || waitingForConfiguration ? 0 : AgentExecutionProtocol.FROZEN_PROMPTS_VERSION
                            },
                            AppliedConfigurationRevision = applied, ConfigurationError = configurationError,
                            Telemetry = new() { RunningCpu = active.Count + markers.Count, FreeBytes = free },
                            LogBatch = welcome.LogProtocolVersion > 0 ? logs.GetBatch() : null
                        };
                        var state = await control.ExchangeAsync<WorkerHeartbeat, WorkerState>("Heartbeat", "State",
                            markers.Heartbeat(heartbeat, welcome.RecoveryProtocolVersion > 0, active.Count), lifetime.Token);
                        logs.Acknowledge(state.LogAcknowledgement);
                        await ConfigureAsync(state.Configuration, state.ConfigurationRevision, markers, lifetime.Token);
                        await markers.ApplyAsync(state, active.Count, lifetime.Token);
                        if (workspace is not null && !waitingForConfiguration && free >= settings.Current.Configuration.MinimumFreeBytes)
                        {
                            await PollAsync(poller, options, workspace, markers.Count, lifetime.Token);
                        }
                        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(welcome.HeartbeatSeconds, 1, 5)), lifetime.Token);
                    }
                }
                catch (WorkerAuthenticationException)
                {
                    throw;
                }
                catch (Exception error) when (!lifetime.IsCancellationRequested && error is IOException or SocketException or
                    HttpRequestException or AuthenticationException or OperationCanceledException)
                {
                    markers.Disconnect();
                    WriteLog("Agent control connection interrupted (" + error.GetType().Name + ").", "Warning");
                    await Task.Delay(TimeSpan.FromSeconds(3), lifetime.Token);
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            await markers.StopAsync();
            await Task.WhenAll(active.Values);
        }
    }

    private async Task ConfigureAsync(WorkerConfiguration value, int revision, AgentLiveMarkerTasks markers, CancellationToken cancellationToken)
    {
        if (applied == revision && workspace is not null)
        {
            if (!markers.Ready)
            {
                markers.Configure(value, workspace.WorkDirectory);
            }
            return;
        }
        waitingForConfiguration = active.Count + markers.Count > 0;
        if (waitingForConfiguration)
        {
            return;
        }
        await settings.SaveRemoteConfigurationAsync(value, revision, cancellationToken);
        try
        {
            WorkerConfigurationValidation.Validate(value, "Agent");
            workspace = new(value, settings.Current.Worker);
            markers.Configure(value, workspace.WorkDirectory);
            Environment.SetEnvironmentVariable("YLR_AGENT_PYTHON", workspace.PythonExecutable);
            Environment.SetEnvironmentVariable("YLR_AGENT_PYTHON_WORK_DIRECTORY", workspace.WorkDirectory);
            configurationError = null;
            applied = revision;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            workspace = null;
            configurationError = "Check the configured Agent Python executable and workspace directory.";
        }
    }

    private async Task PollAsync(HttpClient poller, WorkerConnectionOptions options, AgentWorkerWorkspace current, int markerCount, CancellationToken cancellationToken)
    {
        while (active.Count + markerCount < settings.Current.Configuration.MaxConcurrentEncodes)
        {
            using var response = await poller.PostAsync("poll", null, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return;
            }
            response.EnsureSuccessStatusCode();
            var assignment = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken)
                ?? throw new InvalidDataException("Missing Agent assignment.");
            var jobId = AgentWorkerWorkspace.Segment(assignment["jobId"]?.GetValue<string>());
            var directory = current.DirectoryFor(assignment["workspaceId"]?.GetValue<string>());
            var previous = active.GetValueOrDefault(jobId, Task.CompletedTask);
            active[jobId] = ExecuteAsync(options, assignment, directory, previous, cancellationToken);
        }
    }

    private async Task ExecuteAsync(WorkerConnectionOptions options, JsonObject assignment, string directory, Task previous, CancellationToken stopping)
    {
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        using var client = AgentWorkerHttpClient.Create(options, assignment);
        var heartbeat = MonitorAsync(client, lease);
        try
        {
            await previous.WaitAsync(lease.Token);
            await AgentJobRunner.RunAsync(client, assignment, directory, lease.Token);
        }
        catch (OperationCanceledException) when (lease.IsCancellationRequested)
        {
            WriteLog("Agent job stopped after cancellation or lease loss.", "Information");
        }
        catch (Exception error)
        {
            WriteLog("Agent job stopped (" + error.GetType().Name + ").", "Error");
        }
        finally
        {
            await lease.CancelAsync();
            await heartbeat;
        }
    }

    private static async Task MonitorAsync(HttpClient client, CancellationTokenSource lease)
    {
        try
        {
            while (!lease.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(4), lease.Token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
                deadline.CancelAfter(AgentWorkerHttpClient.CONTROL_TIMEOUT);
                using var response = await client.PostAsync("heartbeat", null, deadline.Token);
                if (!response.IsSuccessStatusCode || (await response.Content.ReadFromJsonAsync<JsonObject>(deadline.Token))?["cancelRequested"]?.GetValue<bool>() != false)
                {
                    break;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or System.Text.Json.JsonException or IOException)
        {
        }
        finally
        {
            await lease.CancelAsync();
        }
    }

    private void WriteLog(string text, string level)
    {
        log(text);
        logs.Append(new() { Level = level, Message = text, Source = "Worker" });
    }
}
