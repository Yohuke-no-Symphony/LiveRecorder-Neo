using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>持久化归档索引任务，按节点容量派发并续租当前执行代次。</summary>
public sealed class OperationsAnalyticsScheduler
{
    private const int LEASE_SECONDS = 90;
    private static readonly UpdateDefinitionBuilder<OperationsAnalyticsJob> Updates = Builders<OperationsAnalyticsJob>.Update;
    private readonly IMongoContext context;
    private readonly IAppPaths paths;
    private readonly OperationsAnalyticsArchiveCatalog archives;
    private readonly OperationsAnalyticsIndexStore indexes;
    private readonly TranscodeWorkerService workers;
    private readonly TimeProvider timeProvider;

    internal OperationsAnalyticsScheduler(IMongoContext context, IAppPaths paths, OperationsAnalyticsArchiveCatalog archives,
        OperationsAnalyticsIndexStore indexes, TranscodeWorkerService workers, TimeProvider timeProvider)
    {
        this.context = context;
        this.paths = paths;
        this.archives = archives;
        this.indexes = indexes;
        this.workers = workers;
        this.timeProvider = timeProvider;
    }

    private IMongoCollection<OperationsAnalyticsJob> Jobs => context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);

    /// <summary>使一个逻辑场次的任务与当前可见归档版本一致。</summary>
    public Task ReconcileSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
        ReconcileIndexAsync(sessionId, prioritize: false, cancellationToken);

    internal async Task<OperationsAnalyticsJob?> ReconcileIndexAsync(string sessionId, bool prioritize, CancellationToken cancellationToken)
    {
        await using var guard = await indexes.LockAsync(sessionId, cancellationToken);
        var existing = await Jobs.Find(value => value.Id == sessionId && value.Kind != OperationsAnalyticsAssignment.BUILD_REPORT)
            .FirstOrDefaultAsync(cancellationToken);
        var archive = await archives.FindAsync(sessionId, cancellationToken);
        if (archive is null && existing is null)
        {
            return null;
        }

        var fingerprint = archive?.Input.Fingerprint ?? "";
        var current = existing is not null && existing.Fingerprint == fingerprint;
        if (current && (existing!.State != "Completed" || indexes.HasIndex(existing)))
        {
            if (prioritize && existing.State == "Queued" && existing.Priority == 0)
            {
                await Jobs.UpdateOneAsync(value => value.Id == sessionId && value.State == "Queued" && value.Fingerprint == fingerprint,
                    Updates.Set(value => value.Priority, 1), cancellationToken: cancellationToken);
            }
            indexes.Prune(existing);
            return existing;
        }

        var available = archive is not null && archive.Input.Sources.Any(source => source.IsAvailable);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var job = new OperationsAnalyticsJob
        {
            Id = sessionId,
            SessionId = sessionId,
            Title = archive?.Title ?? existing?.Title ?? "",
            CreatedAtUtc = now,
            LastProgressAtUtc = now,
            Attempt = existing?.Attempt ?? 0,
            Priority = prioritize ? 1 : existing?.Priority ?? 0,
            Fingerprint = fingerprint,
            State = available ? "Queued" : archive is null ? "Retired" : "Unavailable",
            Stage = available ? "WaitingForWorker" : "Completed",
            FinishedAtUtc = available ? null : now
        };
        if (existing is null)
        {
            await Jobs.InsertOneAsync(job, cancellationToken: cancellationToken);
        }
        else
        {
            var replaced = await Jobs.ReplaceOneAsync(value => value.Id == sessionId && value.Attempt == existing.Attempt
                && value.State == existing.State && value.Fingerprint == existing.Fingerprint, job, cancellationToken: cancellationToken);
            if (replaced.MatchedCount == 0)
            {
                return null;
            }
        }
        indexes.Prune(job);
        return job;
    }

    internal async Task<WorkerState> HeartbeatAsync(string workerId, WorkerHeartbeat heartbeat, CancellationToken cancellationToken,
        string? authenticatedSecretHash = null, Func<bool>? connectionIsCurrent = null)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, cancellationToken);
        var worker = await workers.RequireAsync(workerId, cancellationToken);
        TranscodeWorkerService.RequireCredential(worker, authenticatedSecretHash);
        TranscodeWorkerService.RequireControlConnection(connectionIsCurrent);
        if (worker.Kind != "Analytics")
        {
            throw new InfrastructureException("运营分析节点类型不匹配。", 409);
        }

        worker.Capabilities = heartbeat.Capabilities ?? worker.Capabilities;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(value => value.Id == worker.Id,
            Builders<TranscodeWorker>.Update.Set(value => value.Capabilities, worker.Capabilities)
                .Set(value => value.LastSeenAtUtc, now).Set(value => value.Telemetry, heartbeat.Telemetry)
                .Set(value => value.AppliedConfigurationRevision, heartbeat.AppliedConfigurationRevision)
                .Set(value => value.ConfigurationError, heartbeat.ConfigurationError), cancellationToken: cancellationToken);

        var state = new WorkerState { Configuration = worker.Configuration, ConfigurationRevision = worker.ConfigurationRevision };
        foreach (var progress in heartbeat.Jobs.Take(64))
        {
            var accepted = await RenewAsync(worker, progress, now, cancellationToken);
            state.Leases.Add(new() { JobId = progress.JobId, Attempt = progress.Attempt, Accepted = accepted, LeaseSeconds = LEASE_SECONDS });
        }
        if (worker.Capabilities.AnalyticsExecutionVersion < 1 || heartbeat.AppliedConfigurationRevision != worker.ConfigurationRevision ||
            heartbeat.ConfigurationError is not null || string.IsNullOrWhiteSpace(worker.Configuration.TempDirectory) ||
            heartbeat.Telemetry.FreeBytes < worker.Configuration.MinimumFreeBytes)
        {
            return state;
        }

        var running = await Jobs.CountDocumentsAsync(value => value.WorkerId == worker.Id && value.State == "Running"
            && value.LeaseUntilUtc > now, cancellationToken: cancellationToken);
        var available = Builders<OperationsAnalyticsJob>.Filter.Where(value =>
            value.State == "Queued" && (value.RetryAtUtc == null || value.RetryAtUtc <= now) ||
            value.State == "Running" && value.LeaseUntilUtc <= now);
        if (worker.Capabilities.AnalyticsExecutionVersion < 2)
        {
            available &= Builders<OperationsAnalyticsJob>.Filter.Ne(value => value.Kind, OperationsAnalyticsAssignment.BUILD_REPORT);
        }
        for (var slot = running; slot < worker.Configuration.MaxConcurrentEncodes; slot++)
        {
            TranscodeWorkerService.RequireControlConnection(connectionIsCurrent);
            var token = TranscodeWorkerService.NewSecret();
            var job = await Jobs.FindOneAndUpdateAsync(available,
                Updates.Set(value => value.State, "Running").Set(value => value.Stage, "Downloading")
                    .Set(value => value.Stages, [])
                    .Set(value => value.WorkerId, worker.Id).Set(value => value.WorkerCredentialHash, worker.SecretHash)
                    .Set(value => value.LeaseUntilUtc, now.AddSeconds(LEASE_SECONDS)).Set(value => value.LastProgressAtUtc, now)
                    .Set(value => value.LeaseTokenHash, TranscodeWorkerService.SecretHash(token)).Set(value => value.Progress, 0)
                    .Set(value => value.RetryAtUtc, null).Set(value => value.ErrorCode, null).Inc(value => value.Attempt, 1),
                new FindOneAndUpdateOptions<OperationsAnalyticsJob>
                {
                    ReturnDocument = ReturnDocument.After,
                    Sort = Builders<OperationsAnalyticsJob>.Sort.Descending(value => value.Priority)
                        .Ascending(value => value.CreatedAtUtc).Ascending(value => value.Id)
                }, cancellationToken);
            if (job is null)
            {
                break;
            }
            state.AnalyticsAssignments.Add(new()
            {
                Kind = job.Kind, JobId = job.Id, Attempt = job.Attempt, LeaseToken = token, Fingerprint = job.Fingerprint
            });
        }
        return state;
    }

    internal static Task ReleaseJobsAsync(IMongoContext context, string workerId, CancellationToken cancellationToken) =>
        context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).UpdateManyAsync(
            value => value.WorkerId == workerId && value.State == "Running",
            Updates.Set(value => value.State, "Queued").Set(value => value.Stage, "WaitingForWorker")
                .Set(value => value.Stages, [])
                .Set(value => value.WorkerId, null).Set(value => value.WorkerCredentialHash, null)
                .Set(value => value.LeaseTokenHash, null).Set(value => value.LeaseUntilUtc, null)
                .Set(value => value.Progress, 0), cancellationToken: cancellationToken);

    private async Task<bool> RenewAsync(TranscodeWorker worker, WorkerJobProgress progress, DateTime now, CancellationToken cancellationToken)
    {
        if (progress.Attempt < 1 || progress.LeaseToken is not { Length: > 0 and <= 256 })
        {
            return false;
        }
        var progressValue = double.IsFinite(progress.Progress) ? Math.Clamp(progress.Progress, 0, 1) : 0;
        var stage = progress.Stage is "Preparing" or "Downloading" or "Indexing" or "Aggregating" or "Uploading" or "Reporting"
            ? progress.Stage : "Indexing";
        var tokenHash = TranscodeWorkerService.SecretHash(progress.LeaseToken);
        var update = Updates.Set(value => value.LeaseUntilUtc, now.AddSeconds(LEASE_SECONDS)).Set(value => value.LastProgressAtUtc, now)
            .Set(value => value.Stage, stage).Set(value => value.Progress, progressValue);
        var stages = WorkerStageSnapshotPolicy.Normalize("Analytics", progress.Stages);
        if (stages.Count > 0)
        {
            update = update.Set(value => value.Stages, stages);
        }
        var result = await Jobs.UpdateOneAsync(value => value.Id == progress.JobId && value.WorkerId == worker.Id
            && value.WorkerCredentialHash == worker.SecretHash && value.Attempt == progress.Attempt
            && value.LeaseTokenHash == tokenHash && value.State == "Running" && value.LeaseUntilUtc > now,
            update, cancellationToken: cancellationToken);
        return result.MatchedCount == 1;
    }
}
