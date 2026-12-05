using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Transcoding.Worker.Execution;
using Yohuke.LiveRecorder.Worker.Common.Storage;
using System.Net.Sockets;
using System.Security.Authentication;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Configuration;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Hosting;

internal static class AnalyticsApplication
{
    internal static async Task RegisterAsync(string path, CancellationToken cancellationToken)
    {
        using var settings = new WorkerSettingsStore(path, "Analytics");
        await settings.LoadAsync(cancellationToken);
        var connection = WorkerConnectionSetup.Configure(settings.Current.Worker, "Analytics worker registration");
        await settings.SaveAsync(settings.Current with { Worker = connection }, cancellationToken);
        var welcome = await ReadAsync(connection, cancellationToken);
        if (string.IsNullOrWhiteSpace(welcome.Configuration.TempDirectory)
            && string.IsNullOrWhiteSpace(settings.Current.Configuration.TempDirectory))
        {
            await EditAsync(settings, welcome, cancellationToken);
        }
        await SynchronizeAsync(settings, welcome, cancellationToken);
        Console.WriteLine("Analytics worker registered and settings synchronized: " + settings.Path);
    }

    internal static async Task ConfigureAsync(string path, CancellationToken cancellationToken)
    {
        using var settings = new WorkerSettingsStore(path, "Analytics");
        await settings.LoadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.Current.Worker.WorkerId) && string.IsNullOrWhiteSpace(settings.Current.Worker.Secret))
        {
            await settings.SaveAsync(settings.Current with { Configuration = AnalyticsSetup.Configure(settings.Current.Configuration) }, cancellationToken);
            Console.WriteLine("Local analytics settings saved. Run 'register' to bind this worker.");
            return;
        }
        settings.Current.Worker.Validate();
        var welcome = await ReadAsync(settings.Current.Worker, cancellationToken);
        await EditAsync(settings, welcome, cancellationToken);
        await SynchronizeAsync(settings, welcome, cancellationToken);
        Console.WriteLine("Analytics settings synchronized: " + settings.Path);
    }

    internal static async Task RunAsync(string path, CancellationToken cancellationToken, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        using var settings = new WorkerSettingsStore(path, "Analytics");
        await settings.LoadAsync(cancellationToken);
        settings.Current.Worker.Validate();
        var delay = 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var welcome = await ReadAsync(settings.Current.Worker, cancellationToken);
                await SynchronizeAsync(settings, welcome, cancellationToken);
                break;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is IOException or SocketException or AuthenticationException or OperationCanceledException)
            {
                log("Unable to synchronize analytics settings (" + error.GetType().Name + "). Retrying.");
                await Task.Delay(TimeSpan.FromSeconds(delay), cancellationToken);
                delay = Math.Min(delay * 2, 30);
            }
        }
        await RunBoundAsync(settings, log, cancellationToken);
    }

    internal static async Task RunBoundAsync(WorkerSettingsStore settings, Action<string> log, CancellationToken cancellationToken)
    {
        var options = settings.Current.Worker;
        var logs = new WorkerLogBuffer();
        using var workspace = new AnalyticsWorkspace(WorkerContentFingerprint.Create(new { options.ApiBaseUrl, options.WorkerId }), log);
        using var transport = new AnalyticsExecutionTransport(options);
        using var permits = new PlatformCollectionPermitTransport(options);
        var requestGate = new PlatformCollectionRequestGate(permits, TimeProvider.System);
        using var sampleTransport = new AudienceMedalWorkerTransport(options);
        using var wall = new AudienceMedalWallReader(requestGate: requestGate);
        using var guardTransport = new GuardRosterWorkerTransport(options);
        using var roster = new GuardRosterReader(requestGate: requestGate);
        using var platformTransport = new PlatformCollectionTransport(options);
        using var platformReader = new PlatformCollectionReader(requestGate: requestGate);
        void LogSamplingFailure(string message, string? jobId = null, string? stage = null)
        {
            log(message);
            logs.Append(new() { Level = "Warning", Message = message, JobId = jobId, Stage = stage });
        }
        var analytics = new AnalyticsWorkerRuntime(log, logs, workspace, transport, new(sampleTransport, wall),
            new(guardTransport, roster, message => LogSamplingFailure(message)), new(platformTransport, platformReader, (assignment, message) =>
            {
                if (assignment.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY)
                {
                    LogSamplingFailure(message, assignment.JobId, PlatformCollectionAssignment.VIDEO_DIRECTORY_STAGE);
                    return;
                }
                if (assignment.Kind is PlatformCollectionAssignment.VIDEO_COMMENTS or PlatformCollectionAssignment.VIDEO_REPLIES)
                {
                    var stage = assignment.Kind == PlatformCollectionAssignment.VIDEO_COMMENTS
                        ? "CollectingVideoComments" : "CollectingVideoReplies";
                    LogSamplingFailure(message, assignment.DirectoryJobId, stage);
                    return;
                }
                LogSamplingFailure(message);
            }), requestGate);
        await new AnalyticsNodeRuntime(options, settings, analytics, workspace, logs, log).RunAsync(cancellationToken);
    }

    private static async Task SynchronizeAsync(WorkerSettingsStore settings, WorkerWelcome welcome, CancellationToken cancellationToken)
    {
        var update = WorkerSettingsSynchronization.CreateUpdate(settings.Current, welcome, "Analytics");
        if (update is not null)
        {
            await using var connection = await WorkerControlClient.ConnectAsync(settings.Current.Worker, cancellationToken);
            welcome = await connection.ExchangeAsync<WorkerHello, WorkerWelcome>("Hello", "Welcome", update, cancellationToken);
        }
        await settings.SaveRemoteConfigurationAsync(welcome.Configuration, welcome.ConfigurationRevision, cancellationToken);
    }

    private static Task EditAsync(WorkerSettingsStore settings, WorkerWelcome welcome, CancellationToken cancellationToken)
    {
        var draft = WorkerSettingsSynchronization.Accept(settings.Current, welcome.Configuration, welcome.ConfigurationRevision, "Analytics")
            with { Configuration = AnalyticsSetup.Configure(welcome.Configuration) };
        return settings.SaveAsync(draft, cancellationToken);
    }

    private static async Task<WorkerWelcome> ReadAsync(WorkerConnectionOptions options, CancellationToken cancellationToken)
    {
        await using var connection = await WorkerControlClient.ConnectAsync(options, cancellationToken);
        return await connection.ExchangeAsync<WorkerHello, WorkerWelcome>("Hello", "Welcome", new()
        {
            Kind = "Analytics", WorkerId = options.WorkerId, Secret = options.Secret
        }, cancellationToken);
    }
}
