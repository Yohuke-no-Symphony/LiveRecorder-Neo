using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

/// <summary>固定分析输入身份并管理独立、可取消的持久作业。</summary>
public sealed class AiAnalysisService(IMongoContext context, LibraryService library, ISettingsStore settingsStore,
    AiArchiveDataSource data, IStatusPublisher publisher, AiLiveMarkerPublisher liveMarkers, AiInputManifestFactory manifests)
{
    private readonly SemaphoreSlim creationGate = new(1, 1);
    private IMongoCollection<AiAnalysisJob> Jobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");

    /// <summary>读取可见录像的共享 AI 后台任务，仅投影公开进度字段。</summary>
    public Task<IReadOnlyList<AiAnalysisJobSummary>> ListAsync(CancellationToken cancellationToken) => ListAsync(true, cancellationToken);

    /// <summary>按用途筛选可见任务，直播记录不要求统计查看权限。</summary>
    public async Task<IReadOnlyList<AiAnalysisJobSummary>> ListAsync(bool canViewAnalytics, CancellationToken cancellationToken)
    {
        var sessions = context.Collection<BroadcastSession>("sessions").AsQueryable();
        var jobs = Jobs.AsQueryable().Where(job => job.Purpose != AiJobPurposes.AUDIENCE_PREFERENCES &&
            job.Purpose != AiJobPurposes.OPERATIONS_QUESTION);
        if (!canViewAnalytics)
        {
            jobs = jobs.Where(job => job.Purpose == AiJobPurposes.LIVE_MARKERS);
        }
        var query = from job in jobs
            join session in sessions on job.SessionId equals session.Id
            where !session.IsTrashed && !session.IsHidden && session.ProjectionReady
            orderby job.CreatedAtUtc descending, job.Id descending
            select new AiAnalysisJob
            {
                Id = job.Id, SessionId = job.SessionId, State = job.State, Progress = job.Progress,
                PromptTokens = job.PromptTokens, CompletionTokens = job.CompletionTokens, EstimatedTokens = job.EstimatedTokens,
                TokenBudget = job.TokenBudget, ModelRequests = job.ModelRequests, ToolCalls = job.ToolCalls,
                RequestRetries = job.RequestRetries,
                ErrorCode = job.ErrorCode, CreatedAtUtc = job.CreatedAtUtc, FinishedAtUtc = job.FinishedAtUtc,
                CancelRequested = job.CancelRequested, Context = job.Context,
                Purpose = job.Purpose, LiveMarkerFileId = job.LiveMarkerFileId, WorkerId = job.WorkerId, Attempt = job.Attempt,
                Snapshot = new AiAnalysisSnapshot { Title = session.Title }
            };
        return (await query.Take(200).ToListAsync(cancellationToken)).Select(AiAnalysisJobSummary.From).ToArray();
    }

    /// <summary>读取最新完整报告和增量报告；读取不会触发模型请求。</summary>
    public Task<AiAnalysisStatus> GetAsync(string sessionId, bool canGenerate, CancellationToken cancellationToken) =>
        GetAsync(sessionId, AiJobPurposes.ANALYSIS, canGenerate, cancellationToken);

    /// <summary>读取指定用途的共享结果，不混用统计分析与记录生成任务。</summary>
    public async Task<AiAnalysisStatus> GetAsync(string sessionId, string purpose, bool canGenerate, CancellationToken cancellationToken)
    {
        RequirePurpose(purpose);
        var detail = await library.GetAsync(sessionId, cancellationToken);
        RequireVisible(detail.Session);
        var settings = await settingsStore.GetAsync(cancellationToken);
        var filter = ForPurpose(purpose) & Builders<AiAnalysisJob>.Filter.Eq(item => item.SessionId, sessionId);
        var jobs = await Jobs.Find(filter).SortByDescending(item => item.CreatedAtUtc).Limit(30).ToListAsync(cancellationToken);
        var completed = await Jobs.Find(filter & Builders<AiAnalysisJob>.Filter.Eq(item => item.State, "Completed"))
            .SortByDescending(item => item.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken);
        var partial = jobs.FirstOrDefault(item => item.State != "Completed" && HasContent(item) &&
            (completed is null || item.CreatedAtUtc > completed.CreatedAtUtc));
        var latest = jobs.FirstOrDefault();
        var identity = AiArchiveDataSource.Identity(data.Fingerprint(detail, settings), settings.Ai, CurrentIdentityPurpose(purpose));
        var missingFile = completed is not null && purpose == AiJobPurposes.LIVE_MARKERS &&
                          !await MarkerPublisher.ExistsAsync(sessionId, completed.LiveMarkerFileId, cancellationToken);
        if (missingFile)
        {
            completed!.Result.LiveMarkerFileId = null;
            if (latest?.Id == completed.Id)
            {
                latest.LiveMarkerFileId = null;
            }
        }
        return new()
        {
            Enabled = settings.Ai.Enabled, CanGenerate = canGenerate,
            CurrentJob = latest is null ? null : AiAnalysisJobSummary.From(latest) with
            {
                Stages = TaskSummaryMapper.PublicAiStages(latest)
            },
            LatestCompleted = completed?.Result, LatestPartial = partial?.Result,
            LatestCompletedStale = completed is not null && (completed.Identity != identity || missingFile),
            LatestPartialStale = partial is not null && partial.Identity != identity,
            Stale = missingFile || (completed ?? partial) is { } report && report.Identity != identity
        };
    }

    /// <summary>同场在途作业去重，已完成快照仅在显式重分析时重新创建。</summary>
    public Task<AiAnalysisJobSummary> CreateAsync(string sessionId, string ownerId, bool force, CancellationToken cancellationToken) =>
        CreateAsync(sessionId, ownerId, "", AiJobPurposes.ANALYSIS, force, cancellationToken);

    /// <summary>为指定用途创建独立任务并固定发起者姓名；强制重生成使用新的文件身份。</summary>
    public async Task<AiAnalysisJobSummary> CreateAsync(string sessionId, string ownerId, string ownerName, string purpose, bool force,
        CancellationToken cancellationToken, string? automaticKey = null, string? requestedJobId = null)
    {
        RequirePurpose(purpose);
        await creationGate.WaitAsync(cancellationToken);
        try
        {
            if (requestedJobId is not null && await Jobs.Find(job => job.Id == requestedJobId && job.OwnerId == ownerId &&
                    job.Purpose == purpose).FirstOrDefaultAsync(cancellationToken) is { } existingRequest)
            {
                return AiAnalysisJobSummary.From(existingRequest);
            }
            var detail = await library.GetAsync(sessionId, cancellationToken);
            RequireVisible(detail.Session);
            if (detail.Session.EndedAtUtc is null)
            {
                throw AiErrors.CreateException("AI_RECORDING_NOT_FINISHED", 409);
            }
            var settings = await settingsStore.GetAsync(cancellationToken);
            AiAnalysisPolicy.Validate(settings.Ai);
            if (!settings.Ai.Enabled)
            {
                throw AiErrors.CreateException("AI_DISABLED", 409);
            }
            if (!double.IsFinite(detail.DurationMs) || detail.DurationMs <= 0)
            {
                throw AiErrors.CreateException("AI_RECORDING_EMPTY", 409);
            }
            await EnsureIndexesAsync(Jobs, cancellationToken);
            if (automaticKey is not null)
            {
                if (automaticKey != sessionId + ":" + purpose || force)
                {
                    throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
                }
                var consumed = await Jobs.Find(item => item.AutomaticKey == automaticKey).FirstOrDefaultAsync(cancellationToken);
                if (consumed is not null)
                {
                    return AiAnalysisJobSummary.From(consumed);
                }
            }
            var activeKey = purpose == AiJobPurposes.ANALYSIS ? sessionId : purpose + ":" + sessionId;
            var purposeFilter = ForPurpose(purpose);
            var active = await Jobs.Find(purposeFilter & Builders<AiAnalysisJob>.Filter.Eq(item => item.ActiveKey, activeKey)).FirstOrDefaultAsync(cancellationToken);
            if (active is not null)
            {
                if (requestedJobId is not null)
                {
                    throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
                }
                return AiAnalysisJobSummary.From(await ClaimAutomaticAsync(active, automaticKey, cancellationToken));
            }
            var fingerprint = data.Fingerprint(detail, settings);
            var identity = AiArchiveDataSource.Identity(fingerprint, settings.Ai, CurrentIdentityPurpose(purpose));
            if (!force && await Jobs.Find(purposeFilter & Builders<AiAnalysisJob>.Filter.Where(item => item.SessionId == sessionId && item.Identity == identity && item.State == "Completed"))
                    .SortByDescending(item => item.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken) is { } existing)
            {
                if (purpose == AiJobPurposes.LIVE_MARKERS && !await MarkerPublisher.ExistsAsync(sessionId, existing.LiveMarkerFileId, cancellationToken))
                {
                    throw AiErrors.CreateException("AI_LIVE_MARKER_FILE_MISSING", 409);
                }
                return AiAnalysisJobSummary.From(await ClaimAutomaticAsync(existing, automaticKey, cancellationToken));
            }
            var input = manifests.Create(detail, settings, out var sourcePaths);
            var snapshot = new AiAnalysisSnapshot
            {
                SessionId = sessionId, Title = input.Title, StartedAtUtc = input.StartedAtUtc, DurationMs = input.DurationMs,
                RecordedDurationMs = input.RecordedDurationMs, TranslationPattern = input.TranslationPattern, SourceFingerprint = input.Fingerprint
            };
            identity = AiArchiveDataSource.Identity(input.Fingerprint, settings.Ai, CurrentIdentityPurpose(purpose));
            var configuration = JsonSerializer.Deserialize<AiSettings>(JsonSerializer.Serialize(settings.Ai, JsonFiles.Options), JsonFiles.Options)!;
            configuration.ApiKey = "";
            configuration.HasApiKey = false;
            configuration.ClearApiKey = false;
            var job = new AiAnalysisJob
            {
                SessionId = sessionId, OwnerId = ownerId, OwnerName = ownerName, Purpose = purpose, ActiveKey = activeKey, Identity = identity,
                InspectionEnabled = purpose == AiJobPurposes.ANALYSIS,
                Provenance = automaticKey is null ? TaskProvenance.User(ownerId, ownerName) : TaskProvenance.Automatic(),
                AutomaticKey = automaticKey, Input = input, SourcePaths = sourcePaths,
                ProtectedProviderKey = settings.Ai.ApiKey, CredentialFingerprint = AiSettingsSecrets.Fingerprint(settings.Ai),
                Snapshot = snapshot, Settings = configuration, TokenBudget = AiAnalysisPolicy.Budget(settings.Ai, snapshot.RecordedDurationMs)
            };
            if (requestedJobId is not null)
            {
                job.Id = requestedJobId;
            }
            job.Result = new() { JobId = job.Id, SessionId = sessionId, Purpose = purpose, SourceFingerprint = snapshot.SourceFingerprint, Model = configuration.Model };
            try
            {
                await Jobs.InsertOneAsync(job, cancellationToken: cancellationToken);
            }
            catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                if (requestedJobId is not null)
                {
                    var replay = await Jobs.Find(item => item.Id == requestedJobId && item.OwnerId == ownerId && item.Purpose == purpose).FirstOrDefaultAsync(cancellationToken);
                    return replay is null ? throw AiErrors.CreateException("AI_JOB_CONFLICT", 409) : AiAnalysisJobSummary.From(replay);
                }
                if (automaticKey is not null && await Jobs.Find(item => item.AutomaticKey == automaticKey).FirstOrDefaultAsync(cancellationToken) is { } consumed)
                {
                    return AiAnalysisJobSummary.From(consumed);
                }
                var concurrent = await Jobs.Find(purposeFilter & Builders<AiAnalysisJob>.Filter.Eq(item => item.ActiveKey, activeKey)).FirstOrDefaultAsync(cancellationToken);
                return concurrent is null ? throw AiErrors.CreateException("AI_JOB_CONFLICT", 409)
                    : AiAnalysisJobSummary.From(await ClaimAutomaticAsync(concurrent, automaticKey, cancellationToken));
            }
            await publisher.PublishAsync("ai-analysis", sessionId, cancellationToken: cancellationToken);
            return AiAnalysisJobSummary.From(job);
        }
        finally
        {
            creationGate.Release();
        }
    }

    private async Task<AiAnalysisJob> ClaimAutomaticAsync(AiAnalysisJob job, string? automaticKey, CancellationToken cancellationToken)
    {
        if (automaticKey is null)
        {
            return job;
        }
        try
        {
            var claimed = await Jobs.FindOneAndUpdateAsync(item => item.Id == job.Id && (item.AutomaticKey == null || item.AutomaticKey == automaticKey),
                Builders<AiAnalysisJob>.Update.Set(item => item.AutomaticKey, automaticKey),
                new FindOneAndUpdateOptions<AiAnalysisJob> { ReturnDocument = ReturnDocument.After }, cancellationToken);
            if (claimed is not null)
            {
                return claimed;
            }
        }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
        }
        return await Jobs.Find(item => item.AutomaticKey == automaticKey).FirstOrDefaultAsync(cancellationToken)
            ?? throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
    }

    /// <summary>取消排队任务或通知后台执行器取消当前请求。</summary>
    public Task CancelAsync(string id, CancellationToken cancellationToken) => CancelAsync(id, true, true, cancellationToken);

    /// <summary>按真实任务用途校验取消权限，发布提交开始后拒绝取消。</summary>
    public async Task CancelAsync(string id, bool canCancelAnalysis, bool canCancelLiveMarkers, CancellationToken cancellationToken)
    {
        var job = await Jobs.Find(item => item.Id == id && item.Purpose != AiJobPurposes.AUDIENCE_PREFERENCES &&
                item.Purpose != AiJobPurposes.OPERATIONS_QUESTION).FirstOrDefaultAsync(cancellationToken)
                  ?? throw AiErrors.CreateException("AI_JOB_NOT_FOUND", 404);
        RequireVisible((await library.GetAsync(job.SessionId, cancellationToken)).Session);
        if (job.Purpose == AiJobPurposes.LIVE_MARKERS ? !canCancelLiveMarkers : !canCancelAnalysis)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_ACCESS_DENIED, 403);
        }
        if (job.State == "Running" && job.PublicationStarted)
        {
            throw AiErrors.CreateException("AI_PUBLICATION_IN_PROGRESS", 409);
        }
        await AiJobStateUpdates.RequestCancellationAsync(Jobs, Builders<AiAnalysisJob>.Filter.Eq(item => item.Id, id), DateTime.UtcNow, cancellationToken);
        if (await Jobs.Find(item => item.Id == id && item.State == "Running" && item.PublicationStarted).AnyAsync(cancellationToken))
        {
            throw AiErrors.CreateException("AI_PUBLICATION_IN_PROGRESS", 409);
        }
        await publisher.PublishAsync("ai-analysis", job.SessionId, cancellationToken: cancellationToken);
    }

    private AiLiveMarkerPublisher MarkerPublisher => liveMarkers;

    private static bool HasContent(AiAnalysisJob job) => job.Purpose == AiJobPurposes.LIVE_MARKERS ? job.Result.LiveMarkers.Count > 0 : job.Result.Topics.Count > 0;

    private static string CurrentIdentityPurpose(string purpose) =>
        purpose == AiJobPurposes.ANALYSIS ? purpose + ":SessionInspection" : purpose;

    private static FilterDefinition<AiAnalysisJob> ForPurpose(string purpose) => purpose == AiJobPurposes.LIVE_MARKERS
        ? Builders<AiAnalysisJob>.Filter.Eq(item => item.Purpose, purpose)
        : Builders<AiAnalysisJob>.Filter.Eq(item => item.Purpose, AiJobPurposes.ANALYSIS) | Builders<AiAnalysisJob>.Filter.Exists("Purpose", false);

    private static void RequirePurpose(string purpose)
    {
        if (purpose is not (AiJobPurposes.ANALYSIS or AiJobPurposes.LIVE_MARKERS))
        {
            throw AiErrors.CreateException("AI_SETTINGS_INVALID");
        }
    }

    private static void RequireVisible(BroadcastSession session)
    {
        if (session.IsHidden || session.IsTrashed || !session.ProjectionReady)
        {
            throw new InfrastructureException(MessageCode.LIVE_MARKER_SESSION_NOT_AVAILABLE, 409);
        }
    }

    internal static Task EnsureIndexesAsync(IMongoCollection<AiAnalysisJob> jobs, CancellationToken cancellationToken) => jobs.Indexes.CreateManyAsync(
    [
        new(Builders<AiAnalysisJob>.IndexKeys.Ascending(item => item.ActiveKey), new CreateIndexOptions<AiAnalysisJob>
        {
            Name = "ai_active_session", Unique = true,
            PartialFilterExpression = new BsonDocument("ActiveKey", new BsonDocument("$type", "string"))
        }),
        new(Builders<AiAnalysisJob>.IndexKeys.Ascending(item => item.AutomaticKey), new CreateIndexOptions<AiAnalysisJob>
        {
            Name = "ai_automatic_session_purpose", Unique = true,
            PartialFilterExpression = new BsonDocument("AutomaticKey", new BsonDocument("$type", "string"))
        }),
        new(Builders<AiAnalysisJob>.IndexKeys.Ascending(item => item.AudienceParentId), new CreateIndexOptions
        {
            Name = "ai_audience_parent"
        }),
        new(Builders<AiAnalysisJob>.IndexKeys.Ascending(item => item.AudienceCoordinator).Ascending(item => item.State), new CreateIndexOptions
        {
            Name = "ai_audience_coordination_state"
        }),
        new(Builders<AiAnalysisJob>.IndexKeys.Ascending(item => item.Purpose).Ascending(item => item.OperationsReportId)
            .Ascending(item => item.OwnerId).Descending(item => item.CreatedAtUtc).Descending(item => item.Id), new CreateIndexOptions
        {
            Name = "ai_operations_turn_history"
        }),
        new(Builders<AiAnalysisJob>.IndexKeys.Ascending(item => item.OperationsReportId).Ascending(item => item.OwnerId)
            .Ascending(item => item.OperationsClientTurnId), new CreateIndexOptions<AiAnalysisJob>
        {
            Name = "ai_operations_client_turn", Unique = true,
            PartialFilterExpression = new BsonDocument("OperationsClientTurnId", new BsonDocument("$type", "string"))
        })
    ], cancellationToken);
}
