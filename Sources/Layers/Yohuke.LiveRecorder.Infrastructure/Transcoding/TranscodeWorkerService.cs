using System.Security.Cryptography;
using System.Text;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Transcoding;

/// <summary>管理远端节点凭据和带版本的运行配置。</summary>
public sealed class TranscodeWorkerService(IMongoContext context, IAppPaths paths)
{
    /// <summary>读取节点管理视图。</summary>
    public async Task<IReadOnlyList<TranscodeWorker>> ListAsync(CancellationToken cancellationToken) =>
        await Workers.Find(FilterDefinition<TranscodeWorker>.Empty).SortBy(x => x.CreatedAtUtc).ToListAsync(cancellationToken);

    /// <summary>创建节点并仅在创建响应中返回随机凭据。</summary>
    public async Task<(TranscodeWorker Worker, string Secret)> CreateAsync(string name, CancellationToken cancellationToken)
    {
        return await CreateAsync(name, "Transcoding", cancellationToken);
    }

    /// <summary>Creates an independently authenticated Worker for the requested task kind.</summary>
    public async Task<(TranscodeWorker Worker, string Secret)> CreateAsync(string name, string kind, CancellationToken cancellationToken)
    {
        var secret = NewSecret();
        var worker = await CreateAsync(name, kind, Guid.NewGuid(), secret, cancellationToken);
        return (worker, secret);
    }

    /// <summary>使用宿主已持久化的唯一标识和随机密钥登记节点，便于中断后按原身份恢复。</summary>
    public async Task<TranscodeWorker> CreateAsync(string name, string kind, Guid id, string secret, CancellationToken cancellationToken)
    {
        ValidateName(name);
        if (id == Guid.Empty || secret.Length != 64 || !secret.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("Worker 的标识或随机凭据无效。");
        }
        if (kind is not ("Transcoding" or "Clipping" or "Recording" or "Analytics" or "Agent"))
        {
            throw new InfrastructureException("Worker 类型无效。");
        }
        var worker = new TranscodeWorker
        {
            Id = id.ToString("N"),
            Name = name.Trim(), Kind = kind, SecretHash = SecretHash(secret),
            Configuration = WorkerConfigurationProjection.Default(kind)
        };
        await Workers.InsertOneAsync(worker, cancellationToken: cancellationToken);
        return worker;
    }

    /// <summary>按配置版本保存后台变更，停用节点立即撤销其租约。</summary>
    public async Task<TranscodeWorker> UpdateAsync(string id, string name, bool enabled, WorkerConfiguration configuration,
        int expectedRevision, CancellationToken cancellationToken)
    {
        await using var identityLock = await WorkerIdentityLock.AcquireAsync(paths, id, cancellationToken);
        ValidateName(name);
        var current = await Workers.Find(x => x.Id == id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InfrastructureException("Worker 不存在。", 404);
        WorkerConfigurationPolicy.Validate(configuration, current.Kind);
        var worker = await Workers.FindOneAndUpdateAsync(x => x.Id == id && x.ConfigurationRevision == expectedRevision,
            Builders<TranscodeWorker>.Update.Set(x => x.Name, name.Trim()).Set(x => x.Enabled, enabled)
                .Set(x => x.Configuration, configuration).Inc(x => x.ConfigurationRevision, 1),
            new FindOneAndUpdateOptions<TranscodeWorker> { ReturnDocument = ReturnDocument.After }, cancellationToken)
            ?? throw new InfrastructureException("Worker 配置已被修改，请刷新后重试。", 409);
        if (!enabled)
        {
            await ReleaseJobsAsync(id, cancellationToken);
        }
        return worker;
    }

    /// <summary>轮换凭据，同时撤销旧连接取得的执行权。</summary>
    public async Task<string> RotateAsync(string id, CancellationToken cancellationToken)
    {
        await using var identityLock = await WorkerIdentityLock.AcquireAsync(paths, id, cancellationToken);
        var secret = NewSecret();
        var changed = await Workers.UpdateOneAsync(x => x.Id == id,
            Builders<TranscodeWorker>.Update.Set(x => x.SecretHash, SecretHash(secret)), cancellationToken: cancellationToken);
        if (changed.MatchedCount == 0)
        {
            throw new InfrastructureException("Worker 不存在。", 404);
        }
        await ReleaseJobsAsync(id, cancellationToken);
        return secret;
    }

    /// <summary>删除节点登记，将其未完成任务交还队列。</summary>
    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        await using var identityLock = await WorkerIdentityLock.AcquireAsync(paths, id, cancellationToken);
        if (await context.Collection<RecordingOwnership>("recordingOwnerships")
                .Find(value => value.OwnerKind == "Worker" && value.OwnerId == id && value.State != "Released").AnyAsync(cancellationToken))
        {
            throw new InfrastructureException("录像节点仍持有房间归属，请先停用并等待录制与补传结束。", 409);
        }
        await Workers.DeleteOneAsync(x => x.Id == id, cancellationToken);
        await ReleaseJobsAsync(id, cancellationToken);
    }

    internal async Task<WorkerState> AgentHeartbeatAsync(string id, WorkerHeartbeat heartbeat, CancellationToken cancellationToken,
        string? expectedHash, Func<bool>? connectionIsCurrent)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, id, cancellationToken);
        var worker = await RequireAsync(id, cancellationToken);
        RequireCredential(worker, expectedHash);
        RequireControlConnection(connectionIsCurrent);
        if (worker.Kind != "Agent")
        {
            throw new InfrastructureException("Worker kind mismatch.", 403);
        }
        await Workers.UpdateOneAsync(value => value.Id == id, Builders<TranscodeWorker>.Update.Set(value => value.LastSeenAtUtc, DateTime.UtcNow)
            .Set(value => value.Telemetry, heartbeat.Telemetry).Set(value => value.Capabilities, heartbeat.Capabilities ?? worker.Capabilities)
            .Set(value => value.AppliedConfigurationRevision, heartbeat.AppliedConfigurationRevision)
            .Set(value => value.ConfigurationError, heartbeat.ConfigurationError), cancellationToken: cancellationToken);
        return new() { ConfigurationRevision = worker.ConfigurationRevision, Configuration = worker.Configuration };
    }

    /// <summary>使用恒定时间比较验证随机 Worker 凭据。</summary>
    public async Task<bool> AuthenticateAsync(string id, string secret, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 256)
        {
            return false;
        }
        var worker = await Workers.Find(x => x.Id == id && (x.Enabled || x.Kind == "Recording")).FirstOrDefaultAsync(cancellationToken);
        return worker is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(worker.SecretHash), Encoding.ASCII.GetBytes(SecretHash(secret)));
    }

    /// <summary>连接时刷新能力，并按版本接收终端提交的配置。</summary>
    public async Task<WorkerWelcome> ConnectAsync(WorkerHello hello, CancellationToken cancellationToken)
    {
        await using var identityLock = await WorkerIdentityLock.AcquireAsync(paths, hello.WorkerId, cancellationToken);
        if (!await AuthenticateAsync(hello.WorkerId, hello.Secret, cancellationToken))
        {
            throw new InfrastructureException("Worker 凭据无效或节点已停用。", 401);
        }
        var registered = await RequireAsync(hello.WorkerId, cancellationToken, true);
        if (hello.Kind != registered.Kind)
        {
            throw new InfrastructureException("Worker 类型与登记类型不符。", 409);
        }
        var filter = Builders<TranscodeWorker>.Filter.Where(x => x.Id == hello.WorkerId && (x.Enabled || x.Kind == "Recording"));
        var update = Builders<TranscodeWorker>.Update.Set(x => x.LastSeenAtUtc, DateTime.UtcNow)
            .Set(x => x.Capabilities, hello.Capabilities);
        if (hello.InitialConfiguration is not null)
        {
            WorkerConfigurationPolicy.Validate(hello.InitialConfiguration, registered.Kind);
            if (hello.ExpectedConfigurationRevision is null)
            {
                throw new InfrastructureException("提交 Worker 配置时必须携带当前版本。", 409);
            }
            filter &= Builders<TranscodeWorker>.Filter.Eq(x => x.ConfigurationRevision, hello.ExpectedConfigurationRevision.Value);
            update = update.Set(x => x.Configuration, hello.InitialConfiguration).Inc(x => x.ConfigurationRevision, 1);
        }
        var worker = await Workers.FindOneAndUpdateAsync(filter, update,
            new FindOneAndUpdateOptions<TranscodeWorker> { ReturnDocument = ReturnDocument.After }, cancellationToken)
            ?? throw new InfrastructureException("Worker 配置已被修改，请重新连接。", 409);
        return new() { Configuration = worker.Configuration, ConfigurationRevision = worker.ConfigurationRevision };
    }

    /// <summary>Registers an authenticated control generation under the same identity lock used by heartbeat dispatch.</summary>
    public async Task<Guid> RegisterControlConnectionAsync(string workerId, string secret, Func<Guid> register,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(register);
        await using var identityLock = await WorkerIdentityLock.AcquireAsync(paths, workerId, cancellationToken);
        if (!await AuthenticateAsync(workerId, secret, cancellationToken))
        {
            throw new InfrastructureException("Worker 凭据无效或节点已停用。", 401);
        }
        return register();
    }

    /// <summary>读取仍被允许执行的节点。</summary>
    public async Task<TranscodeWorker> RequireAsync(string id, CancellationToken cancellationToken, bool allowDisabledRecording = false) =>
        await Workers.Find(x => x.Id == id && (x.Enabled || allowDisabledRecording && x.Kind == "Recording")).FirstOrDefaultAsync(cancellationToken)
        ?? throw new InfrastructureException("Worker 已停用或不存在。", 401);

    private IMongoCollection<TranscodeWorker> Workers => context.Collection<TranscodeWorker>("transcodeWorkers");

    private async Task ReleaseJobsAsync(string id, CancellationToken cancellationToken)
    {
        await OperationsAnalyticsScheduler.ReleaseJobsAsync(context, id, cancellationToken);
        await ReleaseAiJobsAsync(id, cancellationToken);
        var recording = await Workers.Find(value => value.Id == id && value.Kind == "Recording").FirstOrDefaultAsync(cancellationToken);
        if (recording is { Enabled: false })
        {
            await context.Collection<RecordingAssignmentRecord>("recordingAssignments").UpdateManyAsync(value => value.OwnerId == id
                && value.OwnerKind == "Worker" && value.State == "Owned",
                Builders<RecordingAssignmentRecord>.Update.Set(value => value.State, "StopRequested"), cancellationToken: cancellationToken);
        }
        await context.Collection<TranscodeJob>("transcodeJobs").UpdateManyAsync(
            x => x.WorkerId == id && (x.State == "Running" || x.State == "Publishing"),
            Builders<TranscodeJob>.Update.Set(x => x.State, "Queued").Set(x => x.Stage, "WaitingForWorker")
                .Set(x => x.WorkerId, null).Set(x => x.LeaseTokenHash, null).Set(x => x.LeaseUntilUtc, null),
            cancellationToken: cancellationToken);
        var jobs = context.Collection<MediaJob>("jobs");
        var active = await jobs.Find(x => x.RemoteWorkerId == id && (x.State == "Running" || x.State == "Publishing"))
            .ToListAsync(cancellationToken);
        foreach (var job in active)
        {
            await using var executionLock = await MediaJobExecutionLock.AcquireAsync(paths, job.Id, cancellationToken);
            await jobs.UpdateOneAsync(x => x.Id == job.Id && x.RemoteWorkerId == id && (x.State == "Running" || x.State == "Publishing"),
                Builders<MediaJob>.Update.Set(x => x.State, "Queued").Set(x => x.RemoteWorkerId, null)
                    .Set(x => x.RemoteLeaseTokenHash, null).Set(x => x.LeaseOwner, null).Set(x => x.LeaseUntilUtc, null),
                cancellationToken: cancellationToken);
        }
    }

    private async Task ReleaseAiJobsAsync(string workerId, CancellationToken cancellationToken)
    {
        var jobs = context.Collection<AiAnalysisJob>("ai_analysis_jobs");
        var pending = await jobs.Find(value => value.WorkerId == workerId && value.State == "Running" && !value.PublicationStarted)
            .ToListAsync(cancellationToken);
        foreach (var candidate in pending)
        {
            await using var executionLock = await AiJobExecutionService.LockJobAsync(paths, candidate.Id, cancellationToken);
            await using var parentLock = candidate.AudienceParentId is { } parentId
                ? await AiJobExecutionService.LockJobAsync(paths, parentId, cancellationToken) : null;
            var active = Builders<AiAnalysisJob>.Filter.Where(value => value.Id == candidate.Id && value.Attempt == candidate.Attempt
                && value.WorkerId == workerId && value.State == "Running" && !value.PublicationStarted);
            while (await jobs.Find(active).FirstOrDefaultAsync(cancellationToken) is { } job)
            {
                var released = await jobs.UpdateOneAsync(AiJobStateUpdates.Current(job),
                    AiJobStateUpdates.Advance(ReleaseAiLease(job, workerId)), cancellationToken: cancellationToken);
                if (released.MatchedCount != 0)
                {
                    break;
                }
            }
        }
    }

    private static UpdateDefinition<AiAnalysisJob> ReleaseAiLease(AiAnalysisJob job, string workerId)
    {
        var unknown = job.RequestInFlight || job.UnsettledModelRequest;
        var interrupted = unknown || job.AudienceParentId is null && job.ModelRequests > 0;
        var cancelled = job.CancelRequested;
        var state = cancelled ? "Cancelled" : interrupted ? "Interrupted" : "Queued";
        var errorCode = cancelled ? "AI_CANCELLED" : interrupted ? "AI_LEASE_LOST" : job.AudienceParentId is null ? null : job.ErrorCode;
        var update = Builders<AiAnalysisJob>.Update.Set(value => value.State, state)
            .Set(value => value.WorkerId, interrupted && !cancelled ? workerId : null).Set(value => value.LeaseTokenHash, null)
            .Set(value => value.RecoveryPreviousLeaseTokenHash, null).Set(value => value.LeaseOwner, null).Set(value => value.LeaseUntilUtc, null)
            .Set(value => value.ReportOnlyRecovery, false).Set(value => value.ErrorCode, errorCode)
            .Set(value => value.RequestInFlight, false).Set(value => value.ReservedTokens, 0)
            .Set(value => value.UnsettledModelRequest, unknown)
            .Set(value => value.UnsettledReservedTokens, job.RequestInFlight ? job.ReservedTokens : job.UnsettledReservedTokens)
            .Set(value => value.EstimatedTokens, job.EstimatedTokens + (job.RequestInFlight ? job.ReservedTokens : 0));
        if (interrupted || cancelled)
        {
            update = update.Set(value => value.ActiveKey, null).Set(value => value.FinishedAtUtc, DateTime.UtcNow)
                .Set(value => value.Result.IsComplete, false).Set(value => value.Result.CompletedAtUtc, null);
        }
        return update;
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
        {
            throw new InfrastructureException("Worker 名称长度必须为 1 至 100 个字符。");
        }
    }

    internal static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    /// <summary>生成绑定节点凭据版本或租约令牌所用的摘要。</summary>
    public static string SecretHash(string value) => TranscodeAssetRegistry.Hash(value);

    internal static void RequireCredential(TranscodeWorker worker, string? expectedHash)
    {
        if (expectedHash is not null && !CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(worker.SecretHash), Encoding.ASCII.GetBytes(expectedHash)))
        {
            throw new InfrastructureException("Worker 连接凭据已被撤销。", 401);
        }
    }

    internal static void RequireControlConnection(Func<bool>? connectionIsCurrent)
    {
        if (connectionIsCurrent is not null && !connectionIsCurrent())
        {
            throw new InfrastructureException("Worker 控制连接已被替代。", 409);
        }
    }
}
