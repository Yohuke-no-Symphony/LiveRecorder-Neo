using System.Security.Cryptography;
using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>交付当前归档快照并原子发布持有效租约的运营索引。</summary>
public sealed class OperationsAnalyticsExecutionService
{
    private const int BUFFER_BYTES = 65536;
    private const int MAXIMUM_CHUNK_BYTES = 8 * 1024 * 1024;
    private static readonly UpdateDefinitionBuilder<OperationsAnalyticsJob> Updates = Builders<OperationsAnalyticsJob>.Update;
    private readonly IMongoContext context;
    private readonly IAppPaths paths;
    private readonly OperationsAnalyticsArchiveCatalog archives;
    private readonly OperationsAnalyticsIndexStore indexes;
    private readonly OperationsAnalyticsReportService reports;
    private readonly TranscodeWorkerService workers;
    private readonly TimeProvider timeProvider;

    internal OperationsAnalyticsExecutionService(IMongoContext context, IAppPaths paths, OperationsAnalyticsArchiveCatalog archives,
        OperationsAnalyticsIndexStore indexes, OperationsAnalyticsReportService reports, TranscodeWorkerService workers, TimeProvider timeProvider)
    {
        this.context = context;
        this.paths = paths;
        this.archives = archives;
        this.indexes = indexes;
        this.reports = reports;
        this.workers = workers;
        this.timeProvider = timeProvider;
    }

    private IMongoCollection<OperationsAnalyticsJob> Jobs => context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);

    /// <summary>获取当前归档投影及已提交文件长度。</summary>
    public async Task<OperationsAnalyticsInput> GetInputAsync(OperationsAnalyticsLease lease, CancellationToken cancellationToken)
    {
        var (job, _) = await RequireJobAsync(lease, false, cancellationToken);
        return (await RequireArchiveAsync(job, cancellationToken)).Input;
    }

    /// <summary>读取跨场次报表的固定范围和派发的索引列表。</summary>
    public async Task<OperationsAnalyticsReportInput> GetReportInputAsync(OperationsAnalyticsLease lease, CancellationToken cancellationToken)
    {
        var (job, _) = await RequireJobAsync(lease, false, cancellationToken);
        await reports.RequireCurrentScopeAsync(job, cancellationToken);
        return await reports.ReadInputAsync(job, cancellationToken);
    }

    /// <summary>读取属于固定快照的一个场次索引。</summary>
    public async Task<FileStream> OpenReportSourceAsync(OperationsAnalyticsLease lease, string sourceId, CancellationToken cancellationToken)
    {
        var (job, _) = await RequireJobAsync(lease, false, cancellationToken);
        var input = await reports.ReadInputAsync(job, cancellationToken);
        var source = input.Sources.FirstOrDefault(value => value.Id == sourceId)
            ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        var index = await Jobs.Find(value => value.Id == source.SessionId && value.Kind != OperationsAnalyticsAssignment.BUILD_REPORT
            && value.State == "Completed" && value.Fingerprint == source.Fingerprint && value.IndexSha256 == source.Sha256 &&
            value.IndexLength == source.Length).FirstOrDefaultAsync(cancellationToken) ?? throw Changed();
        await RequireArchiveAsync(index, cancellationToken);
        return OpenSource(indexes.IndexPath(index), source.Length);
    }

    /// <summary>打开固定来源，供受鉴权的流式传输使用。</summary>
    public async Task<FileStream> OpenSourceAsync(OperationsAnalyticsLease lease, string sourceId, CancellationToken cancellationToken)
    {
        var (job, _) = await RequireJobAsync(lease, false, cancellationToken);
        var archive = await RequireArchiveAsync(job, cancellationToken);
        if (!archive.SourcePaths.TryGetValue(sourceId, out var path))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
        var source = archive.Input.Sources.Single(value => value.Id == sourceId);
        return OpenSource(path, source.Length);
    }

    private static FileStream OpenSource(string path, long length)
    {
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                BUFFER_BYTES, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length == length)
            {
                return stream;
            }
            stream.Dispose();
        }
        catch (IOException)
        {
            throw Changed();
        }
        throw Changed();
    }

    /// <summary>读取当前执行代次已提交的成品字节数。</summary>
    public async Task<long> GetUploadOffsetAsync(OperationsAnalyticsLease lease, long length, CancellationToken cancellationToken)
    {
        await using var guard = await indexes.LockAsync(lease.JobId, cancellationToken);
        var (job, worker) = await RequireJobAsync(lease, false, cancellationToken);
        if (job.Kind != OperationsAnalyticsAssignment.BUILD_REPORT)
        {
            await RequireArchiveAsync(job, cancellationToken);
        }
        RequireLength(length, worker);
        var file = new FileInfo(indexes.UploadPath(job));
        var offset = file.Exists ? file.Length : 0;
        if (offset > length)
        {
            throw new InfrastructureException("运营分析上传长度已变化。", 409);
        }
        return offset;
    }

    /// <summary>追加单个有界数据块，失败时恢复原有上传偏移。</summary>
    public async Task<long> UploadAsync(OperationsAnalyticsLease lease, long offset, long length, long chunkLength, Stream content,
        CancellationToken cancellationToken)
    {
        if (offset < 0 || chunkLength is <= 0 or > MAXIMUM_CHUNK_BYTES || offset > length || chunkLength > length - offset)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        await using var guard = await indexes.LockAsync(lease.JobId, cancellationToken);
        var (job, worker) = await RequireJobAsync(lease, false, cancellationToken);
        if (job.Kind != OperationsAnalyticsAssignment.BUILD_REPORT)
        {
            await RequireArchiveAsync(job, cancellationToken);
        }
        RequireLength(length, worker);
        indexes.Prune(job);
        var path = indexes.UploadPath(job);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var target = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, BUFFER_BYTES, true);
        if (target.Length != offset)
        {
            throw new InfrastructureException("运营分析上传偏移已变化。", 409);
        }
        target.Position = offset;
        try
        {
            var buffer = new byte[BUFFER_BYTES];
            var remaining = chunkLength;
            while (remaining > 0)
            {
                var count = (int)Math.Min(buffer.Length, remaining);
                await content.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken);
                await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                remaining -= count;
            }
            await target.FlushAsync(cancellationToken);
            return target.Length;
        }
        catch
        {
            target.SetLength(offset);
            throw;
        }
    }

    /// <summary>核验成品与当前输入版本，并提交可幂等重试的发布结果。</summary>
    public async Task CompleteAsync(OperationsAnalyticsLease lease, OperationsAnalyticsIndexUpload upload, CancellationToken cancellationToken)
    {
        var reportingStarted = timeProvider.GetTimestamp();
        if (upload.Sha256 is not { Length: 64 } || !upload.Sha256.All(char.IsAsciiHexDigitLower))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        await using var guard = await indexes.LockAsync(lease.JobId, cancellationToken);
        var (job, worker) = await RequireJobAsync(lease, true, cancellationToken);
        await RequireCurrentInputAsync(job, cancellationToken);
        RequireLength(upload.Length, worker);
        if (upload.Fingerprint != job.Fingerprint)
        {
            throw Changed();
        }
        if (job.State == "Completed")
        {
            if (job.IndexLength == upload.Length && job.IndexSha256 == upload.Sha256 && indexes.HasIndex(job))
            {
                return;
            }
            throw new InfrastructureException("运营分析任务已发布其他成品。", 409);
        }

        var staged = indexes.UploadPath(job);
        var published = indexes.IndexPath(job);
        var candidate = File.Exists(staged) ? staged : published;
        var coverage = job.ReportCoverage;
        string? reportUserName = null;
        if (job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT)
        {
            var input = await reports.ReadInputAsync(job, cancellationToken);
            var report = await ValidateReportAsync(candidate, input, upload, cancellationToken);
            coverage = report.Coverage;
            if (report.Subject is { } subject)
            {
                var names = await reports.ResolveUserNamesAsync(job, [subject], cancellationToken, input);
                reportUserName = names.GetValueOrDefault(subject.Detail.Uid);
            }
        }
        else
        {
            await ValidateIndexAsync(candidate, job, upload, cancellationToken);
        }
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, lease.WorkerId, cancellationToken);
        await RequireCurrentInputAsync(job, cancellationToken);
        var (current, _) = await RequireJobAsync(lease, false, cancellationToken);
        if (candidate != published)
        {
            File.Move(candidate, published, overwrite: true);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var reported = OperationsAnalyticsStages.ReadCompletion(upload.Stages);
        var stages = OperationsAnalyticsStages.Close(reported.Count > 0 ? reported : current.Stages, "Completed", now,
            reportingElapsedMs: timeProvider.GetElapsedTime(reportingStarted).TotalMilliseconds);
        var result = await Jobs.UpdateOneAsync(ActiveLease(job, now),
            Updates.Set(value => value.State, "Completed").Set(value => value.Stage, "Completed")
                .Set(value => value.Stages, stages)
                .Set(value => value.LeaseUntilUtc, null).Set(value => value.LastProgressAtUtc, now)
                .Set(value => value.FinishedAtUtc, now).Set(value => value.Progress, 1)
                .Set(value => value.IndexLength, upload.Length).Set(value => value.IndexSha256, upload.Sha256)
                .Set(value => value.ReportCoverage, coverage).Set(value => value.ReportUserName, reportUserName),
            cancellationToken: cancellationToken);
        if (result.MatchedCount == 0)
        {
            throw Expired();
        }
    }

    /// <summary>记录节点无法继续的任务，资源暂不足时交还队列。</summary>
    public async Task FinishAsync(OperationsAnalyticsLease lease, WorkerJobResult result, CancellationToken cancellationToken)
    {
        var requeue = result.State == "Queued" && result.ErrorCode == "WorkerCapacityUnavailable";
        if (!requeue && result.State != "Failed")
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        await using var guard = await indexes.LockAsync(lease.JobId, cancellationToken);
        var (job, _) = await RequireJobAsync(lease, false, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var errorCode = result.ErrorCode == "OPERATIONS_ANALYTICS_WORKER_STORAGE"
            ? "OPERATIONS_ANALYTICS_WORKER_STORAGE" : "OPERATIONS_ANALYTICS_WORKER_FAILED";
        var reported = WorkerStageSnapshotPolicy.Normalize("Analytics", result.Stages);
        List<WorkerStageSnapshot> stages = requeue ? [] :
            OperationsAnalyticsStages.Close(reported.Count > 0 ? reported : job.Stages, "Failed", now, errorCode);
        var changed = await Jobs.UpdateOneAsync(ActiveLease(job, now),
            Updates.Set(value => value.State, requeue ? "Queued" : "Failed")
                .Set(value => value.Stage, requeue ? "WaitingForWorker" : stages.LastOrDefault(stage => stage.State == "Failed")?.Id ?? job.Stage)
                .Set(value => value.Stages, stages).Set(value => value.Progress, requeue ? 0 : job.Progress)
                .Set(value => value.WorkerId, requeue ? null : job.WorkerId)
                .Set(value => value.ErrorCode, requeue ? null : errorCode).Set(value => value.LastProgressAtUtc, now)
                .Set(value => value.WorkerCredentialHash, null).Set(value => value.LeaseTokenHash, null).Set(value => value.LeaseUntilUtc, null)
                .Set(value => value.RetryAtUtc, requeue ? now.AddSeconds(30) : null).Set(value => value.FinishedAtUtc, requeue ? null : now),
            cancellationToken: cancellationToken);
        if (changed.MatchedCount == 0)
        {
            throw Expired();
        }
        job.State = requeue ? "Queued" : "Failed";
        indexes.Prune(job);
    }

    private async Task<(OperationsAnalyticsJob Job, TranscodeWorker Worker)> RequireJobAsync(OperationsAnalyticsLease lease,
        bool allowCompleted, CancellationToken cancellationToken)
    {
        if (lease.Attempt < 1 || lease.Token is not { Length: > 0 and <= 256 })
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var worker = await workers.RequireAsync(lease.WorkerId, cancellationToken);
        if (worker.Kind != "Analytics")
        {
            throw new InfrastructureException(MessageCode.REQUEST_UNAUTHORIZED, 401);
        }
        var tokenHash = TranscodeWorkerService.SecretHash(lease.Token);
        var job = await Jobs.Find(value => value.Id == lease.JobId && value.WorkerId == worker.Id
            && value.WorkerCredentialHash == worker.SecretHash && value.Attempt == lease.Attempt && value.LeaseTokenHash == tokenHash)
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null || (job.State != "Running" || job.LeaseUntilUtc <= timeProvider.GetUtcNow().UtcDateTime ||
            job.LeaseUntilUtc is null) && !(allowCompleted && job.State == "Completed"))
        {
            throw Expired();
        }
        return (job, worker);
    }

    private async Task<OperationsAnalyticsArchive> RequireArchiveAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken)
    {
        var archive = await archives.FindAsync(job.SessionId, cancellationToken);
        return archive is not null && archive.Input.Fingerprint == job.Fingerprint ? archive : throw Changed();
    }

    private Task RequireCurrentInputAsync(OperationsAnalyticsJob job, CancellationToken cancellationToken) =>
        job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT
            ? reports.RequireCurrentScopeAsync(job, cancellationToken)
            : RequireArchiveAsync(job, cancellationToken);

    private static FilterDefinition<OperationsAnalyticsJob> ActiveLease(OperationsAnalyticsJob job, DateTime now) =>
        Builders<OperationsAnalyticsJob>.Filter.Where(value => value.Id == job.Id && value.State == "Running" && value.Attempt == job.Attempt
            && value.WorkerId == job.WorkerId && value.WorkerCredentialHash == job.WorkerCredentialHash
            && value.LeaseTokenHash == job.LeaseTokenHash && value.Fingerprint == job.Fingerprint && value.LeaseUntilUtc > now);

    private static void RequireLength(long length, TranscodeWorker worker)
    {
        if (length < 1 || length > worker.Configuration.MaxCacheBytes)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID, 413);
        }
    }

    private static async Task ValidateIndexAsync(string path, OperationsAnalyticsJob job, OperationsAnalyticsIndexUpload upload,
        CancellationToken cancellationToken)
    {
        await using var stream = OpenSource(path, upload.Length);
        var prefix = new byte[(int)Math.Min(stream.Length, BUFFER_BYTES)];
        await stream.ReadExactlyAsync(prefix, cancellationToken);
        if (!HasMatchingHeader(prefix, job))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        stream.Position = 0;
        await ValidateHashAsync(stream, upload.Sha256, cancellationToken);
    }

    private static async Task<(OperationsAnalyticsCoverage Coverage, OperationsAnalyticsUserArtifact? Subject)> ValidateReportAsync(
        string path, OperationsAnalyticsReportInput input, OperationsAnalyticsIndexUpload upload, CancellationToken cancellationToken)
    {
        await using (var stream = OpenSource(path, upload.Length))
        {
            await ValidateHashAsync(stream, upload.Sha256, cancellationToken);
        }
        try
        {
            var report = await OperationsAnalyticsReportArtifact.ReadAsync<OperationsAnalyticsReport>(path, "summary.json", cancellationToken);
            if (report is not null && OperationsAnalyticsReportArtifact.Matches(report, input))
            {
                var subject = input.Query.Uid is { } uid ? await OperationsAnalyticsReportArtifact.ReadReportSubjectAsync(
                    path, uid, report.Totals?.InteractionUsers, cancellationToken) : null;
                return (report.Coverage, subject);
            }
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        throw new InfrastructureException(MessageCode.REQUEST_INVALID);
    }

    private static async Task ValidateHashAsync(Stream stream, string expected, CancellationToken cancellationToken)
    {
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        if (hash != expected)
        {
            throw new InfrastructureException("运营分析索引校验失败。", 409);
        }
    }

    private static bool HasMatchingHeader(ReadOnlySpan<byte> prefix, OperationsAnalyticsJob job)
    {
        var reader = new Utf8JsonReader(prefix, isFinalBlock: false, state: default);
        var schema = false;
        var session = false;
        var fingerprint = false;
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                if (!reader.Read())
                {
                    break;
                }
                switch (name)
                {
                    case "schemaVersion":
                        schema = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var version)
                            && version == OperationsAnalyticsIndex.CURRENT_SCHEMA_VERSION;
                        break;
                    case "sessionId":
                        session = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(job.SessionId);
                        break;
                    case "fingerprint":
                        fingerprint = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(job.Fingerprint);
                        break;
                    case "rows":
                        return schema && session && fingerprint && reader.TokenType == JsonTokenType.StartArray;
                    default:
                        if (!reader.TrySkip())
                        {
                            return false;
                        }
                        break;
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }
        return false;
    }

    private static InfrastructureException Changed() => new("运营分析任务的归档版本已变化。", 409);

    private static InfrastructureException Expired() => new("运营分析任务租约已失效。", 409);
}
