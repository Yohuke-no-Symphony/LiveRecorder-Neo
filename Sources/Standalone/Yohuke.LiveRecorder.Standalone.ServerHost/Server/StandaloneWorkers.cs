using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class StandaloneWorkers(IServiceProvider services, ManagedIdentityStore identities)
{
    internal static IReadOnlyDictionary<string, string> Kinds { get; } = new Dictionary<string, string>
    {
        ["recording"] = "Recording", ["transcoding"] = "Transcoding", ["clip"] = "Clipping", ["analytics"] = "Analytics", ["agent"] = "Agent"
    };

    private IEnumerable<KeyValuePair<string, string>> ManagedKinds => identities.State.Workers.ContainsKey("ai")
        ? Kinds.Append(KeyValuePair.Create("ai", "Analytics")) : Kinds;

    private readonly IMongoContext context = services.GetRequiredService<IMongoContext>();
    private readonly TranscodeWorkerService registry = services.GetRequiredService<TranscodeWorkerService>();
    private readonly WorkerConnectionStatusTracker connections = services.GetRequiredService<WorkerConnectionStatusTracker>();

    internal async Task PrepareAsync(string root, int webPort, int controlPort, CancellationToken cancellationToken, string? selected = null)
    {
        var workers = (await registry.ListAsync(cancellationToken)).ToDictionary(worker => worker.Id);
        foreach (var (slug, kind) in ManagedKinds)
        {
            if (selected is not null && slug != selected)
            {
                continue;
            }
            var identity = identities.State.Workers[slug];
            var id = identity.Id.ToString("N");
            if (!workers.TryGetValue(id, out var worker))
            {
                worker = await registry.CreateAsync($"Standalone {kind}", kind, identity.Id, identity.Secret, cancellationToken);
            }
            if (worker.Kind != kind)
            {
                throw new InvalidDataException($"本机 {kind} Worker 的登记类型与此数据目录不匹配。");
            }
            if (worker.Enabled && !await registry.AuthenticateAsync(id, identity.Secret, cancellationToken))
            {
                identity = identity with { Secret = await registry.RotateAsync(id, cancellationToken) };
                var saved = new Dictionary<string, ManagedWorkerIdentity>(identities.State.Workers) { [slug] = identity };
                await identities.SaveAsync(identities.State with { Workers = saved }, cancellationToken);
            }
            var directory = Path.Combine(root, "worker", slug);
            var workspace = Path.Combine(directory, "work");
            StandaloneFiles.RejectLink(directory);
            StandaloneFiles.RejectLink(workspace);
            Directory.CreateDirectory(workspace);
            var configuration = kind == "Agent" ? worker.Configuration : worker.Configuration with { TempDirectory = workspace, FfmpegPath = "ffmpeg", FfprobePath = "ffprobe" };
            if (kind == "Agent")
            {
                var previousDirectory = configuration.PythonWorkDirectory;
                var previousRoot = StandaloneFiles.Manifest(root).LastRoot.Replace('\\', '/').TrimEnd('/') + "/";
                var portable = previousDirectory.Replace('\\', '/');
                var comparison = previousRoot.StartsWith('/') ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var currentDirectory = string.IsNullOrWhiteSpace(previousDirectory) ? Path.Combine(directory, "python-work") : previousDirectory;
                if (portable.StartsWith(previousRoot, comparison))
                {
                    var rebased = Path.GetFullPath(Path.Combine(root, portable[previousRoot.Length..]));
                    if (!StandaloneFiles.Within(rebased, root))
                    {
                        throw new InvalidDataException("Python 工作目录超出了实例目录。");
                    }
                    currentDirectory = rebased;
                }
                configuration = configuration with { PythonWorkDirectory = currentDirectory };
            }
            if (configuration != worker.Configuration)
            {
                worker = await registry.UpdateAsync(id, worker.Name, worker.Enabled, configuration, worker.ConfigurationRevision, cancellationToken);
            }
            var settings = Path.Combine(directory, "settings.json");
            StandaloneFiles.RejectLink(settings);
            StandaloneFiles.RejectLink(settings + ".lock");
            await ManagedWorkerSettings.WriteAsync(settings, kind, id, identity.Secret, webPort, controlPort, worker.Configuration,
                worker.ConfigurationRevision, cancellationToken);
        }
    }

    internal async Task<string> PythonWorkDirectoryAsync(string? directory, CancellationToken cancellationToken)
    {
        var id = identities.State.Workers["agent"].Id.ToString("N");
        var worker = await registry.RequireAsync(id, cancellationToken);
        if (directory is null)
        {
            return worker.Configuration.PythonWorkDirectory;
        }
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new InvalidDataException("请选择 Python 工作目录的绝对路径。");
        }
        var selected = Path.GetFullPath(directory);
        StandaloneFiles.RejectLink(selected);
        Directory.CreateDirectory(selected);
        await registry.UpdateAsync(id, worker.Name, worker.Enabled, worker.Configuration with { PythonWorkDirectory = selected },
            worker.ConfigurationRevision, cancellationToken);
        return selected;
    }

    internal async Task<StandaloneWorker[]> GetAsync(CancellationToken cancellationToken)
    {
        var workers = (await registry.ListAsync(cancellationToken)).ToDictionary(worker => worker.Id);
        var result = new List<StandaloneWorker>(Kinds.Count);
        foreach (var slug in ManagedKinds.Select(pair => pair.Key))
        {
            var id = identities.State.Workers[slug].Id.ToString("N");
            if (!workers.TryGetValue(id, out var worker))
            {
                result.Add(new(slug, "error", false, null, "节点的服务器登记已移除。"));
                continue;
            }
            var online = connections.IsOnline(id);
            var state = "offline";
            if (!worker.Enabled)
            {
                state = "disabled";
            }
            else if (!string.IsNullOrEmpty(worker.ConfigurationError))
            {
                state = "error";
            }
            else if (online)
            {
                var telemetry = worker.Telemetry;
                state = telemetry.RunningCpu > 0 || telemetry.RunningGpu > 0 || telemetry.ActiveRecordings > 0
                    || telemetry.PendingUploadBytes > 0 ? "busy" : "online";
            }
            result.Add(new(slug, state, online, worker.LastSeenAtUtc, worker.ConfigurationError));
        }
        return result.ToArray();
    }

    internal async Task<string[]> GetActivitiesAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var sessions = context.Collection<BroadcastSession>("sessions").Find(item => item.EndedAtUtc == null && !item.IsHidden && !item.IsTrashed)
            .Project(item => new { item.Title, item.RoomId }).ToListAsync(cancellationToken);
        var uploads = context.Collection<RecordingAssignmentRecord>("recordingAssignments").Find(item => item.State != "Released" && item.PendingUploadBytes > 0)
            .Project(item => new { item.RoomId, item.PendingUploadBytes }).ToListAsync(cancellationToken);
        var media = context.Collection<MediaJob>("jobs").Find(job => (job.State == "Running" || job.State == "Publishing") && job.LeaseUntilUtc > now)
            .Project(job => new { job.Title, job.Id }).ToListAsync(cancellationToken);
        var transcodes = context.Collection<TranscodeJob>("transcodeJobs").Find(job => (job.State == "Running" || job.State == "Publishing") && job.LeaseUntilUtc > now)
            .Project(job => new { job.Title, job.ProfileName, job.Id }).ToListAsync(cancellationToken);
        var analytics = context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).Find(job => job.State == "Running" && job.LeaseUntilUtc > now)
            .Project(job => new { job.Title, job.Id }).ToListAsync(cancellationToken);
        var ai = context.Collection<AiAnalysisJob>("ai_analysis_jobs").Find(job => job.State == "Running" && job.LeaseUntilUtc > now)
            .Project(job => new { job.Purpose, job.Id }).ToListAsync(cancellationToken);
        var monitored = context.Collection<Streamer>("streamers").Find(room => room.Enabled && room.IsMonitored)
            .Project(room => new { room.Name, room.RoomId }).ToListAsync(cancellationToken);
        var working = GetAsync(cancellationToken);
        await Task.WhenAll(sessions, uploads, media, transcodes, analytics, ai, monitored, working);

        var result = new List<string>();
        result.AddRange((await sessions).Select(item => $"正在录制　{item.Title}（直播间 {item.RoomId}）"));
        result.AddRange((await uploads).Select(item => $"待补传　直播间 {item.RoomId}（{item.PendingUploadBytes:N0} 字节）"));
        result.AddRange((await media).Select(item => $"媒体任务　{item.Title}（{item.Id}）"));
        result.AddRange((await transcodes).Select(item => $"转码　{item.Title} {item.ProfileName}（{item.Id}）"));
        result.AddRange((await analytics).Select(item => $"运营分析　{item.Title}（{item.Id}）"));
        result.AddRange((await ai).Select(item => $"AI 分析　{item.Purpose}（{item.Id}）"));
        var managed = ManagedKinds.ToDictionary();
        result.AddRange((await working).Where(item => item.State == "busy").Select(item => $"{managed[item.Kind]} Worker 正在执行任务"));
        result.AddRange((await monitored).Select(room => $"停机期间可能漏录　{room.Name}（直播间 {room.RoomId}）"));
        return result.ToArray();
    }
}
