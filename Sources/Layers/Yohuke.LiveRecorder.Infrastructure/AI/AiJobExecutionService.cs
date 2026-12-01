using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

/// <summary>以持久执行身份保存 AI 检查点，模型调用始终由独立节点承担。</summary>
public sealed partial class AiJobExecutionService(IMongoContext context, ISettingsStore settingsStore, IAppPaths paths,
    TranscodeWorkerService workers, LibraryService library, ISecretProtector protector, IStatusPublisher publisher,
    AiLiveMarkerPublisher liveMarkers, AiInputManifestFactory manifests, AiConnectionTestCoordinator probes,
    OperationsAudiencePreferencesService? audience = null, TaskEventLogStore? events = null, OperationsQuestionService? questions = null)
{
    private const int LEGACY_MAX_ARCHIVE_PAGES = 24;
    private AiAudienceToolReceiptStore ToolReceipts { get; } = new(context);

    private IMongoCollection<AiAnalysisJob> Jobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");
    private IMongoCollection<AiAnalysisJob> CurrentJobs => Jobs.WithReadPreference(ReadPreference.Primary);
    private static FilterDefinitionBuilder<AiAnalysisJob> Filters => Builders<AiAnalysisJob>.Filter;
    private static UpdateDefinitionBuilder<AiAnalysisJob> Updates => Builders<AiAnalysisJob>.Update;
    private OperationsQuestionService? Questions => questions;
    private OperationsAudiencePreferencesService? Audience => audience;

    /// <summary>在有效租约下领取不含主站文件路径的模型执行参数。</summary>
    public async Task<AiExecutionSpecification> GetExecutionAsync(string workerId, string jobId, int attempt, string token, CancellationToken cancellationToken)
    {
        await RequireWorkerAsync(workerId, cancellationToken);
        if (probes.Contains(jobId))
        {
            return probes.Specification(workerId, jobId, attempt, token);
        }
        await using var jobLock = await LockAsync(jobId, cancellationToken);
        var job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        while (job.Input is null)
        {
            var input = manifests.Legacy(job);
            List<string> sourcePaths = [job.Snapshot.EvidenceRelativePath];
            if (await TryUpdateAsync(job, AiJobStateUpdates.Current(job) & AiJobStateUpdates.ValidLease & Filters.Eq(value => value.Input, null),
                    Updates.Set(value => value.Input, input).Set(value => value.SourcePaths, sourcePaths), cancellationToken))
            {
                job.Input = input;
                job.SourcePaths = sourcePaths;
                break;
            }
            job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        }
        var settings = (await settingsStore.GetAsync(cancellationToken)).Ai;
        AiAnalysisMemory? memory = null;
        while (job.Context.ConversationPath is { Length: > 0 } relative)
        {
            try
            {
                await using var input = File.OpenRead(MediaPaths.Resolve(paths.DataDirectory, relative));
                memory = await JsonSerializer.DeserializeAsync<AiAnalysisMemory>(input, JsonFiles.Options, cancellationToken)
                    ?? throw AiErrors.CreateException("AI_PROCESS_INTERRUPTED", 410);
                break;
            }
            catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
                if (job.Context.ConversationPath == relative)
                {
                    throw AiErrors.CreateException("AI_PROCESS_INTERRUPTED", 410);
                }
            }
        }
        return new()
        {
            Execution = AiExecutionMapper.ToExecution(job), Input = job.Input ?? throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410),
            Memory = memory, CheckpointSequence = job.CheckpointSequence,
            AudienceInput = job.Purpose is AiJobPurposes.AUDIENCE_PREFERENCES or AiJobPurposes.OPERATIONS_QUESTION ? job.AudienceInput : null,
            OperationsQuestion = job.Purpose == AiJobPurposes.OPERATIONS_QUESTION
                ? await Questions!.WorkerInputAsync(job, cancellationToken) : null,
            ApiKey = string.IsNullOrEmpty(settings.ApiKey) ? "" : protector.Unprotect(settings.ApiKey)
        };
    }

    /// <summary>只授权清单中固定版本和长度的来源，不接收节点提供的文件路径。</summary>
    public async Task<AiSourceAsset> GetSourceAsync(string workerId, string jobId, int attempt, string token, string sourceId,
        CancellationToken cancellationToken)
    {
        await using var jobLock = await LockAsync(jobId, cancellationToken);
        var job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        if (job.Input is null || !int.TryParse(sourceId, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || index < 0 || index >= job.Input.Sources.Count || index >= job.SourcePaths.Count)
        {
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        var source = job.Input.Sources[index];
        var path = MediaPaths.Resolve(job.Input.PreparedSnapshot ? paths.DataDirectory : paths.RecordsDirectory, job.SourcePaths[index]);
        var file = new FileInfo(path);
        if (source.Id != sourceId || !file.Exists || file.Length < source.Length || file.LastWriteTimeUtc.Ticks != source.LastWriteUtcTicks)
        {
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        return new(path, source.Length);
    }

    /// <summary>在当前分片的租约内读取并确认一页固定范围的原始资料。</summary>
    public async Task<AiAudienceArchivePage> ReadAudienceArchiveAsync(string workerId, string jobId, int attempt, string token,
        AiAudienceArchiveQuery query, CancellationToken cancellationToken)
    {
        if (!AiAudienceArchiveQuery.IsSupportedKind(query.Kind) || query.SourceId is not { Length: > 0 and <= 32 } ||
            !double.IsFinite(query.FromMs) || !double.IsFinite(query.ToMs) || query.ToMs <= query.FromMs ||
            query.ToMs - query.FromMs > AiAudienceArchiveQuery.MAXIMUM_WINDOW_MS ||
            query.Limit is < 1 or > AiAudienceArchiveQuery.MAXIMUM_PAGE_SIZE || query.Cursor < 0 ||
            query.Search?.Length > AiAudienceArchiveQuery.MAXIMUM_SEARCH_LENGTH)
        {
            return new() { Error = "REQUEST_INVALID" };
        }
        query = query with
        {
            Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim(),
            Cursor = query.Cursor == 0 ? null : query.Cursor
        };
        var key = Hash(query);
        var windowKey = Hash(query with { Cursor = null, Limit = 0 });
        while (true)
        {
            var job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
            var source = job.AudienceInput?.ArchiveSources?.FirstOrDefault(item => item.Id == query.SourceId);
            if (audience is null || !AllowsReportTools(job) || source is null ||
                query.FromMs < source.FromMs || query.ToMs > source.ToMs)
            {
                return new() { Error = "REQUEST_INVALID" };
            }
            if (job.InspectionEnabled && job.AudienceInput!.InspectionEnabled)
            {
                var execution = new AiAudienceToolExecution(ToolReceipts, audience);
                return await execution.ReadArchiveAsync(job, source, query,
                    () => RequireActiveToolExecutionAsync(workerId, jobId, attempt, token, cancellationToken),
                    receipt => PublishToolReceiptAsync(job, receipt, workerId, attempt, token, cancellationToken), cancellationToken);
            }
            if (query.Limit > AiAudienceArchiveQuery.LEGACY_MAXIMUM_PAGE_SIZE)
            {
                return new() { Error = "REQUEST_INVALID" };
            }
            if (job.AudienceArchiveReads.FirstOrDefault(receipt => receipt.Key == key) is { } recorded)
            {
                await RequireActiveAudienceParentAsync(job, cancellationToken);
                return recorded.Page;
            }
            if (job.AudienceArchiveReads.Count >= LEGACY_MAX_ARCHIVE_PAGES)
            {
                return new() { Error = "AI_CALL_LIMIT_REACHED" };
            }
            var previous = query.Cursor is null ? null : job.AudienceArchiveReads.LastOrDefault(receipt =>
                receipt.WindowKey == windowKey && receipt.Page.NextCursor == query.Cursor);
            if (query.Cursor.HasValue && previous is null)
            {
                return new() { Error = "REQUEST_INVALID" };
            }

            AiAudienceArchivePage page;
            try
            {
                page = await audience!.ReadArchiveAsync(job, source, query, cancellationToken);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException ||
                error is InfrastructureException { StatusCode: 404 or 409 or 410 })
            {
                return new() { Error = "AI_SOURCE_UNAVAILABLE" };
            }
            if (page.Error is not null)
            {
                return page;
            }
            if (page.Items.Count > query.Limit || page.NextCursor is { } next && next <= (query.Cursor ?? 0) ||
                previous is not null && previous.Page.Revision != page.Revision)
            {
                return new() { Error = "AI_SOURCE_UNAVAILABLE" };
            }
            if (await TryUpdateAsync(job, AiJobStateUpdates.Current(job) & AiJobStateUpdates.ValidLease,
                    Updates.Push(value => value.AudienceArchiveReads, new AiAudienceArchiveReceipt(key, windowKey, page)), cancellationToken))
            {
                await RequireActiveAudienceParentAsync(job, cancellationToken);
                return page;
            }
        }
    }

    /// <summary>在当前运营分片的租约内，查询场次统计或讨论时段。</summary>
    public async Task<AiSessionInspectionPage> ReadSessionInspectionAsync(string workerId, string jobId, int attempt, string token,
        AiSessionInspectionQuery query, CancellationToken cancellationToken)
    {
        var metrics = query.Kind == AiSessionInspectionQuery.METRICS;
        var hasRange = query.FromMs.HasValue || query.ToMs.HasValue;
        if (!metrics && query.Kind != AiSessionInspectionQuery.HOTSPOTS ||
            query.SourceId is { Length: 0 or > AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH } ||
            query.Cursor < 0 || query.Limit is < 1 or > AiSessionInspectionQuery.MAXIMUM_PAGE_SIZE ||
            metrics && (query.SourceId is null || query.Baseline) || !metrics && hasRange)
        {
            return new() { Error = "REQUEST_INVALID" };
        }
        var job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        if (audience is null || !AllowsReportTools(job) ||
            !job.InspectionEnabled || job.AudienceInput is not { InspectionEnabled: true, ArchiveSources: { } sources })
        {
            return new() { Error = "REQUEST_INVALID" };
        }
        if (metrics && job.Purpose == AiJobPurposes.OPERATIONS_QUESTION && job.AudienceUid is not null)
        {
            return new() { Error = AiSessionInspectionPage.METRICS_FORBIDDEN };
        }
        var source = sources.FirstOrDefault(item => item.Id == query.SourceId);
        if (query.SourceId is not null && source is null ||
            hasRange && (source is null || query.FromMs is not { } from || query.ToMs is not { } to ||
                !double.IsFinite(from) || !double.IsFinite(to) || from < source.FromMs || to > source.ToMs || to <= from))
        {
            return new() { Error = "REQUEST_INVALID" };
        }
        query = query with { Cursor = query.Cursor == 0 ? null : query.Cursor, Limit = query.Limit ?? AiSessionInspectionQuery.DEFAULT_PAGE_SIZE };
        var execution = new AiAudienceToolExecution(ToolReceipts, audience);
        return await execution.InspectAsync(job, query,
            () => RequireActiveToolExecutionAsync(workerId, jobId, attempt, token, cancellationToken),
            receipt => PublishToolReceiptAsync(job, receipt, workerId, attempt, token, cancellationToken), cancellationToken);
    }

    private async Task<AiAudienceToolReceipt> PublishToolReceiptAsync(AiAnalysisJob job, AiAudienceToolReceipt receipt, string workerId,
        int attempt, string token, CancellationToken cancellationToken)
    {
        await using var jobLock = await LockAsync(job.Id, cancellationToken);
        await using var parentLock = await LockAudienceParentAsync(job, cancellationToken);
        await RequireActiveToolExecutionAsync(workerId, job.Id, attempt, token, cancellationToken);
        return await ToolReceipts.PublishAsync(receipt, cancellationToken);
    }

    private async Task RequireActiveToolExecutionAsync(string workerId, string jobId, int attempt, string token, CancellationToken cancellationToken)
    {
        var current = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        if (current.AudienceParentId is not null)
        {
            await RequireActiveAudienceParentAsync(current, cancellationToken);
        }
    }

    private static bool AllowsReportTools(AiAnalysisJob job) => job.Purpose == AiJobPurposes.OPERATIONS_QUESTION ||
        job.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && job.AudienceParentId is not null;

    /// <summary>严格按序幂等确认进度，只有持有当前执行代次的节点可以推进检查点。</summary>
    public async Task<AiCheckpointAcknowledgement> CheckpointAsync(string workerId, string jobId, int attempt, string token,
        AiExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        await RequireWorkerAsync(workerId, cancellationToken);
        if (probes.Contains(jobId))
        {
            return probes.Checkpoint(workerId, jobId, attempt, token, checkpoint);
        }
        await using var jobLock = await LockAsync(jobId, cancellationToken);
        var job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        var expected = CheckpointFence(job);
        await using var parentLock = await LockAudienceParentAsync(job, cancellationToken);
        var parent = job.AudienceParentId is null ? null : await RequireActiveAudienceParentAsync(job, cancellationToken);
        var hash = Hash(checkpoint);
        if (Repeated(job, checkpoint.Sequence, hash))
        {
            if (parent is not null && checkpoint.Execution.RequestInFlight)
            {
                await RequireActiveAudienceParentAsync(job, cancellationToken);
            }
            return new() { Sequence = job.CheckpointSequence, State = job.ReportOnlyRecovery ? "ReportOnly" : job.State };
        }
        await ValidateAsync(job, checkpoint.Execution, checkpoint.Sequence, checkpoint.Memory, cancellationToken);
        if (job.Purpose == AiJobPurposes.OPERATIONS_QUESTION)
        {
            ValidateAudienceRound(job, checkpoint.Execution, checkpoint.Memory);
            if (job.ReportOnlyRecovery && !checkpoint.Execution.RequestInFlight && (job.RequestInFlight || job.UnsettledModelRequest))
            {
                job.ReportOnlyRecovery = false;
            }
        }
        if (parent is not null)
        {
            ValidateAudienceRound(job, checkpoint.Execution, checkpoint.Memory);
            if (checkpoint.Execution.RequestInFlight && await AudienceCallBudgetAsync(parent, job, cancellationToken) is { } budgetState)
            {
                return new() { Sequence = job.CheckpointSequence, State = budgetState };
            }
            if (job.ReportOnlyRecovery && !checkpoint.Execution.RequestInFlight && (job.RequestInFlight || job.UnsettledModelRequest))
            {
                job.ReportOnlyRecovery = false;
            }
        }
        Apply(job, checkpoint.Execution);
        job = await CommitCheckpointAsync(job, expected, checkpoint.Sequence, hash, checkpoint.Memory,
            completing: false, writeStages: false, cancellationToken);
        if (parent is not null && checkpoint.Execution.RequestInFlight)
        {
            await RequireActiveAudienceParentAsync(job, cancellationToken);
        }
        return new() { Sequence = job.CheckpointSequence, State = job.ReportOnlyRecovery ? "ReportOnly" : job.State };
    }

    /// <summary>校验终态与证据身份，保存结果后由主站幂等发布直播记录。</summary>
    public async Task<AiCheckpointAcknowledgement> CompleteAsync(string workerId, string jobId, int attempt, string token,
        AiExecutionResult result, CancellationToken cancellationToken)
    {
        await RequireWorkerAsync(workerId, cancellationToken);
        if (probes.Contains(jobId))
        {
            return probes.Complete(workerId, jobId, attempt, token, result);
        }
        await using var jobLock = await LockAsync(jobId, cancellationToken);
        var job = await ReadJobAsync(jobId, cancellationToken);
        RequireIdentity(job, workerId, attempt, token);
        var hash = Hash(result);
        if (Repeated(job, result.Sequence, hash))
        {
            job = await PublishPendingAsync(job, cancellationToken);
            await CleanCompletedToolReceiptsAsync(job, cancellationToken);
            return new() { Sequence = job.CheckpointSequence, State = job.State };
        }
        job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken);
        var expected = CheckpointFence(job);
        await ValidateAsync(job, result.Execution, result.Sequence, result.Memory, cancellationToken);
        await using var parentLock = await LockAudienceParentAsync(job, cancellationToken);
        if (job.AudienceParentId is not null)
        {
            await RequireActiveAudienceParentAsync(job, cancellationToken);
            ValidateAudienceRound(job, result.Execution, result.Memory);
            if (result.Execution.RequestInFlight)
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
        }
        var question = job.Purpose == AiJobPurposes.OPERATIONS_QUESTION;
        var awaitingReply = question && result.Execution.State == "AwaitingReply";
        if (question && (result.Execution.RequestInFlight || awaitingReply && result.Memory is null))
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        if (question)
        {
            ValidateAudienceRound(job, result.Execution, result.Memory);
        }
        if (!awaitingReply && result.Execution.State is not ("Completed" or "Partial" or "Failed" or "Interrupted" or "Cancelled"))
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        Apply(job, result.Execution);
        if (result.Stages.Count > 0)
        {
            var stages = result.Stages;
            if (stages.Count > 4 || stages.Select(value => value.Id).Distinct().Count() != stages.Count
                || stages.Any(value => value.Id is not ("Downloading" or "Preparing" or "Analyzing" or "Reporting")
                    || !double.IsFinite(value.Progress) || value.Progress is < 0 or > 100
                    || !double.IsFinite(value.ElapsedMs) || value.ElapsedMs < 0))
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
            job.Stages = stages.Select(value => new WorkerStageSnapshot
            {
                Id = value.Id, State = value.State, Progress = value.Progress,
                StartedAtUtc = value.StartedAtUtc, FinishedAtUtc = value.FinishedAtUtc,
                ElapsedMs = value.ElapsedMs, ErrorCode = value.ErrorCode
            }).ToList();
        }
        job.State = result.Execution.State;
        if (job.RequestInFlight)
        {
            job.State = "Interrupted";
            job.ErrorCode ??= "AI_REQUEST_UNKNOWN";
            job.UnsettledModelRequest = true;
            job.UnsettledReservedTokens = job.ReservedTokens;
            job.EstimatedTokens += job.ReservedTokens;
            job.ReservedTokens = 0;
            job.RequestInFlight = false;
        }
        if (job.State == "Completed" && !HasCompleteResult(job))
        {
            throw AiErrors.CreateException(job.Purpose switch
            {
                AiJobPurposes.OPERATIONS_QUESTION => "AI_RESPONSE_INVALID",
                AiJobPurposes.AUDIENCE_PREFERENCES => "AI_AUDIENCE_RESULT_INVALID",
                _ => "AI_LIVE_MARKER_RESULT_INVALID"
            }, 409);
        }
        if (job.State != "Completed")
        {
            job.Result.IsComplete = false;
            job.Result.CompletedAtUtc = null;
        }
        if (awaitingReply)
        {
            PauseQuestionTurn(job);
        }
        else if (job.State == "Completed" && job.Purpose == AiJobPurposes.LIVE_MARKERS)
        {
            job.PublicationStarted = true;
            job.Context.Phase = "Publishing";
            job.State = "Running";
        }
        else
        {
            Finalize(job);
        }
        job = await CommitCheckpointAsync(job, expected, result.Sequence, hash, result.Memory,
            completing: true, writeStages: result.Stages.Count > 0, cancellationToken);
        job = await PublishPendingAsync(job, cancellationToken);
        await CleanCompletedToolReceiptsAsync(job, cancellationToken);
        return new() { Sequence = job.CheckpointSequence, State = job.State };
    }

    private Task CleanCompletedToolReceiptsAsync(AiAnalysisJob job, CancellationToken cancellationToken) =>
        job.State == "Completed" && (job.InspectionEnabled && job.AudienceParentId is not null || job.Purpose == AiJobPurposes.OPERATIONS_QUESTION)
            ? ToolReceipts.DeleteAsync(job.Id, cancellationToken) : Task.CompletedTask;

    /// <summary>只续租匹配执行身份且仍允许执行的任务。</summary>
    public async Task<bool> RenewAsync(string workerId, WorkerJobProgress progress, CancellationToken cancellationToken)
    {
        if (probes.Contains(progress.JobId))
        {
            return probes.Renew(workerId, progress.JobId, progress.Attempt, progress.LeaseToken);
        }
        await using var jobLock = await LockAsync(progress.JobId, cancellationToken);
        try
        {
            var job = await RequireAsync(workerId, progress.JobId, progress.Attempt, progress.LeaseToken, cancellationToken);
            var now = DateTime.UtcNow;
            var active = AiJobStateUpdates.LeaseIdentity(job) & Filters.Eq(value => value.State, "Running") & AiJobStateUpdates.ValidLease;
            var executing = active & Filters.Ne(value => value.CancelRequested, true) & Filters.Ne(value => value.PublicationStarted, true);
            var renewed = await Jobs.UpdateOneAsync(executing, Updates.Max(value => value.LeaseUntilUtc, (DateTime?)now.AddSeconds(90)),
                cancellationToken: cancellationToken);
            if (renewed.MatchedCount == 0)
            {
                return await CurrentJobs.Find(active & Filters.Eq(value => value.PublicationStarted, true)).AnyAsync(cancellationToken);
            }
            if (progress.Stages.Count > 0)
            {
                await Jobs.UpdateOneAsync(executing, Updates.Set(value => value.Stages, progress.Stages), cancellationToken: cancellationToken);
            }
            await PublishStatusAsync(job, cancellationToken);
            return true;
        }
        catch (InfrastructureException error) when (error.StatusCode is 409 or 410)
        {
            return false;
        }
    }

    /// <summary>使用旧租约证明恢复同一代次，已知响应仅取得回传权限。</summary>
    public async Task<WorkerJobRecoveryStatus> RecoverAsync(string workerId, WorkerJobRecoveryRequest request,
        AiRecoveryCheckpoint? local, CancellationToken cancellationToken)
    {
        await using var jobLock = await LockAsync(request.JobId, cancellationToken);
        var rejected = new WorkerJobRecoveryStatus { JobId = request.JobId, Attempt = request.Attempt };
        if (string.IsNullOrEmpty(request.LeaseToken) || request.NextLeaseToken is not { Length: >= 16 and <= 256 } ||
            request.NextLeaseToken == request.LeaseToken)
        {
            return rejected;
        }
        var previousToken = TranscodeWorkerService.SecretHash(request.LeaseToken);
        var nextToken = TranscodeWorkerService.SecretHash(request.NextLeaseToken);
        AiAnalysisJob? verified = null;
        while (await FindCurrentAsync(request.JobId, cancellationToken) is { } job)
        {
            var replay = job.LeaseTokenHash == nextToken &&
                (job.RecoveryPreviousLeaseTokenHash == previousToken || job is { ExecutionRevision: 0, RecoveryPreviousLeaseTokenHash: null });
            if (job.WorkerId != workerId || job.Attempt != request.Attempt || job.LeaseTokenHash != previousToken && !replay)
            {
                break;
            }
            verified = job;
            if (StoppedRecovery(job, rejected) is { } stopped)
            {
                return stopped.Disposition == "Rejected"
                    ? await RejectRecoveryAsync(job, stopped, job.CancelRequested ? "AI_CANCELLED" : "AI_LEASE_LOST", cancellationToken)
                    : stopped;
            }
            await using var parentLock = await LockAudienceParentAsync(job, cancellationToken);
            if (job.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES &&
                await AudienceRecoveryErrorAsync(workerId, job, cancellationToken) is { } errorCode)
            {
                return await RejectRecoveryAsync(job, rejected, errorCode, cancellationToken);
            }
            if (job.Purpose == AiJobPurposes.OPERATIONS_QUESTION)
            {
                if (Questions is null || (await RequireWorkerAsync(workerId, cancellationToken)).Capabilities.AiExecutionVersion < OperationsQuestionInput.EXECUTION_VERSION ||
                    await Questions.HasLaterTurnAsync(job, cancellationToken))
                {
                    return rejected;
                }
                try
                {
                    await RequireQuestionExecutionAsync(job, cancellationToken);
                }
                catch (InfrastructureException error) when (error.StatusCode is 409 or 410)
                {
                    return rejected;
                }
            }
            if (job.Purpose == AiJobPurposes.ANALYSIS && job.InspectionEnabled &&
                (await RequireWorkerAsync(workerId, cancellationToken)).Capabilities.AiExecutionVersion < AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION)
            {
                return rejected;
            }
            if (job.PublicationStarted)
            {
                var publication = await PublishPendingAsync(job, cancellationToken);
                if (StoppedRecovery(publication, rejected) is { } finished)
                {
                    return finished;
                }
                continue;
            }

            var now = DateTime.UtcNow;
            var expected = AiJobStateUpdates.Current(job);
            if (replay && job.State == "Running")
            {
                if (job.LeaseUntilUtc > now)
                {
                    return await ConfirmRecoveryAsync(job, rejected, job.ReportOnlyRecovery,
                        Math.Max(1, (int)(job.LeaseUntilUtc.Value - now).TotalSeconds), cancellationToken);
                }
                expected &= AiJobStateUpdates.Expired(now);
            }

            var activeKey = job.Purpose switch
            {
                AiJobPurposes.ANALYSIS => job.SessionId,
                AiJobPurposes.AUDIENCE_PREFERENCES => OperationsAudiencePreferencesService.ActiveKey(job),
                AiJobPurposes.OPERATIONS_QUESTION => OperationsQuestionService.ActiveKey(job),
                _ => job.Purpose + ":" + job.SessionId
            };
            if (await CurrentJobs.Find(value => value.Id != job.Id && value.ActiveKey == activeKey).AnyAsync(cancellationToken))
            {
                return await RejectRecoveryAsync(job, rejected, "AI_JOB_CONFLICT", cancellationToken);
            }
            var sameRequest = local is not null && local.ModelRequests == job.ModelRequests && local.Sequence >= job.CheckpointSequence;
            var unsettled = job.RequestInFlight || job.UnsettledModelRequest;
            var unsent = unsettled && sameRequest && !local!.HasDispatchedRequest;
            var known = sameRequest && local!.HasKnownResponse;
            if (unsettled && !known && !unsent)
            {
                if (job is { State: "Interrupted", ErrorCode: "AI_REQUEST_UNKNOWN" } ||
                    await InterruptAsync(job, "AI_REQUEST_UNKNOWN", cancellationToken, expected))
                {
                    return await RejectRecoveryAsync(job, rejected with { State = "Interrupted" }, "AI_REQUEST_UNKNOWN", cancellationToken);
                }
                continue;
            }
            var reportOnly = !unsent && (unsettled || job.State == "Interrupted" || replay && job.ReportOnlyRecovery);
            var update = Updates.Set(value => value.State, "Running").Set(value => value.ActiveKey, activeKey)
                .Set(value => value.LeaseTokenHash, nextToken).Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(90))
                .Set(value => value.RecoveryPreviousLeaseTokenHash, previousToken)
                .Set(value => value.ReportOnlyRecovery, reportOnly).Set(value => value.FinishedAtUtc, null);
            if (unsent)
            {
                update = Updates.Combine(update, ReleaseUnsentReservation(job));
            }
            try
            {
                if (await UpdateStatusAsync(job, expected, update, cancellationToken))
                {
                    job.FinishedAtUtc = null;
                    return await ConfirmRecoveryAsync(job, rejected, reportOnly, rejected.LeaseSeconds, cancellationToken);
                }
            }
            catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                return await RejectRecoveryAsync(job, rejected, "AI_JOB_CONFLICT", cancellationToken);
            }
        }
        return await RejectRecoveryAsync(verified, rejected, "AI_LEASE_LOST", cancellationToken);
    }

    private static WorkerJobRecoveryStatus? StoppedRecovery(AiAnalysisJob job, WorkerJobRecoveryStatus rejected)
    {
        if (job.State is "Completed" or "Failed" or "Cancelled" or "Partial" or "AwaitingReply" ||
            job is { AudienceParentId: not null, State: "Interrupted", RequestInFlight: false, UnsettledModelRequest: false })
        {
            return rejected with { Disposition = "Completed", State = job.State };
        }
        if (job.CancelRequested)
        {
            return rejected with { State = "Cancelling" };
        }
        return job.State is "Running" or "Interrupted" ? null : rejected;
    }

    private async Task<WorkerJobRecoveryStatus> ConfirmRecoveryAsync(AiAnalysisJob job, WorkerJobRecoveryStatus reply, bool reportOnly,
        int leaseSeconds, CancellationToken cancellationToken)
    {
        if (job.AudienceParentId is not null)
        {
            try
            {
                await RequireActiveAudienceParentAsync(job, cancellationToken);
            }
            catch (InfrastructureException error) when (error.Code == "AI_LEASE_LOST")
            {
                return await RejectRecoveryAsync(job, reply, "AI_LEASE_LOST", cancellationToken);
            }
        }
        return reply with { Disposition = reportOnly ? "ReportOnly" : "Resume", State = "Running", LeaseSeconds = leaseSeconds };
    }

    private async Task<WorkerJobRecoveryStatus> RejectRecoveryAsync(AiAnalysisJob? job, WorkerJobRecoveryStatus reply, string code,
        CancellationToken cancellationToken)
    {
        if (job is not null)
        {
            await OperationsAudienceAnalysisDiagnostics.RecordRecoveryRejectionAsync(events, job, code, cancellationToken);
        }
        return reply;
    }

    private async Task<string?> AudienceRecoveryErrorAsync(string workerId, AiAnalysisJob job, CancellationToken cancellationToken)
    {
        try
        {
            var worker = await RequireWorkerAsync(workerId, cancellationToken);
            if (worker.Capabilities.AiExecutionVersion < AudienceExecutionVersion(job))
            {
                return "AI_LEASE_LOST";
            }
            await RequireAudienceExecutionAsync(job, cancellationToken);
            return null;
        }
        catch (InfrastructureException error)
        {
            return error.Code ?? "AI_LEASE_LOST";
        }
    }

    private static UpdateDefinition<AiAnalysisJob> ReleaseUnsentReservation(AiAnalysisJob job) =>
        Updates.Set(value => value.RequestInFlight, false).Set(value => value.ReservedTokens, 0)
            .Set(value => value.ModelRequests, Math.Max(0, job.ModelRequests - 1))
            .Set(value => value.EstimatedTokens, Math.Max(0, job.EstimatedTokens - job.UnsettledReservedTokens))
            .Set(value => value.UnsettledModelRequest, false).Set(value => value.UnsettledReservedTokens, 0);

    /// <summary>恢复发布并停止过期或撤销的任务；未知请求从不重新排队。</summary>
    public async Task MaintainAsync(CancellationToken cancellationToken)
    {
        var pending = await CurrentJobs.Find(Filters.Ne(value => value.AudienceCoordinator, true) & Filters.Eq(value => value.State, "Running")
            & (Filters.Eq(value => value.PublicationStarted, true) | Filters.Eq(value => value.CancelRequested, true) | AiJobStateUpdates.Expired(DateTime.UtcNow)))
            .Limit(100).ToListAsync(cancellationToken);
        foreach (var candidate in pending)
        {
            await using var jobLock = await LockAsync(candidate.Id, cancellationToken);
            var job = await CurrentJobs.Find(value => value.Id == candidate.Id && value.State == "Running").FirstOrDefaultAsync(cancellationToken);
            if (job is null)
            {
                continue;
            }
            var expected = AiJobStateUpdates.Current(job);
            if (job.PublicationStarted)
            {
                await PublishPendingAsync(job, cancellationToken);
                continue;
            }
            if (job.CancelRequested)
            {
                job.State = "Cancelled";
                job.ErrorCode = "AI_CANCELLED";
                job.Result.IsComplete = false;
                job.Result.CompletedAtUtc = null;
                Finalize(job);
                await UpdateStatusAsync(job, expected, TerminalUpdate(job), cancellationToken);
                continue;
            }
            var cutoff = DateTime.UtcNow;
            if (job.LeaseUntilUtc > cutoff)
            {
                continue;
            }
            expected &= AiJobStateUpdates.Expired(cutoff);
            if (CanPauseQuestionTurn(job))
            {
                try
                {
                    await RequireQuestionExecutionAsync(job, cancellationToken);
                }
                catch (InfrastructureException error) when (error.StatusCode is 409 or 410)
                {
                    continue;
                }
                PauseQuestionTurn(job);
                await UpdateStatusAsync(job, expected, EndLease(Updates.Set(value => value.State, job.State)
                    .Set(value => value.ReportOnlyRecovery, false), job), cancellationToken);
                continue;
            }
            if (!job.RequestInFlight && job.Context.Phase is "Completed" or "Publishing" && HasCompleteResult(job))
            {
                if (job.Purpose is AiJobPurposes.AUDIENCE_PREFERENCES or AiJobPurposes.OPERATIONS_QUESTION)
                {
                    try
                    {
                        if (job.Purpose == AiJobPurposes.OPERATIONS_QUESTION)
                        {
                            await RequireQuestionExecutionAsync(job, cancellationToken);
                        }
                        else
                        {
                            await RequireAudienceExecutionAsync(job, cancellationToken);
                        }
                    }
                    catch (InfrastructureException error) when (error.StatusCode is 409 or 410)
                    {
                        continue;
                    }
                }
                if (job.Purpose == AiJobPurposes.LIVE_MARKERS)
                {
                    if (await UpdateStatusAsync(job, expected, Updates.Set(value => value.PublicationStarted, true), cancellationToken))
                    {
                        job.PublicationStarted = true;
                        await PublishPendingAsync(job, cancellationToken);
                    }
                }
                else
                {
                    job.State = "Completed";
                    Finalize(job);
                    await UpdateStatusAsync(job, expected, TerminalUpdate(job), cancellationToken);
                }
                continue;
            }
            if ((job.ModelRequests == 0 || job.AudienceParentId is not null || job.Purpose == AiJobPurposes.OPERATIONS_QUESTION) &&
                !job.RequestInFlight && !job.UnsettledModelRequest && job.WorkerId is not null)
            {
                await UpdateStatusAsync(job, expected, Updates.Set(value => value.State, "Queued").Set(value => value.WorkerId, null)
                    .Set(value => value.LeaseOwner, null).Set(value => value.LeaseTokenHash, null).Set(value => value.LeaseUntilUtc, null)
                    .Set(value => value.RecoveryPreviousLeaseTokenHash, null).Set(value => value.ReportOnlyRecovery, false), cancellationToken);
            }
            else
            {
                await InterruptAsync(job, "AI_PROCESS_INTERRUPTED", cancellationToken, expected);
            }
        }
    }

    internal async Task<AiAnalysisJob> RequireAsync(string workerId, string jobId, int attempt, string token,
        CancellationToken cancellationToken, bool verifyQuestionArchiveScope = true)
    {
        var worker = await RequireWorkerAsync(workerId, cancellationToken);
        var job = await ReadJobAsync(jobId, cancellationToken);
        RequireIdentity(job, workerId, attempt, token);
        if (job.AudienceCoordinator || job.State != "Running" || job.LeaseUntilUtc is null || job.LeaseUntilUtc <= DateTime.UtcNow ||
            job.CancelRequested && !job.PublicationStarted)
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
        var configuration = await settingsStore.GetAsync(cancellationToken);
        var settings = configuration.Ai;
        var code = !settings.Enabled ? "AI_DISABLED"
            : AiConnectionTestCoordinator.ConfigurationFingerprint(settings) != AiConnectionTestCoordinator.ConfigurationFingerprint(job.Settings)
                || AiSettingsSecrets.Fingerprint(settings) != job.CredentialFingerprint ? "AI_CONFIGURATION_CHANGED" : null;
        if (code is not null && !job.PublicationStarted)
        {
            await InterruptAsync(job, code, cancellationToken);
            throw AiErrors.CreateException(code, 409);
        }
        if (job.InspectionEnabled && worker.Capabilities.AiExecutionVersion < AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION)
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
        if (job.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES)
        {
            if (worker.Capabilities.AiExecutionVersion < AudienceExecutionVersion(job))
            {
                throw AiErrors.CreateException("AI_LEASE_LOST", 409);
            }
            await RequireAudienceExecutionAsync(job, cancellationToken);
            return job;
        }
        if (job.Purpose == AiJobPurposes.OPERATIONS_QUESTION)
        {
            if (worker.Capabilities.AiExecutionVersion < OperationsQuestionInput.EXECUTION_VERSION)
            {
                throw AiErrors.CreateException("AI_LEASE_LOST", 409);
            }
            await RequireQuestionExecutionAsync(job, cancellationToken, verifyQuestionArchiveScope);
            return job;
        }
        SessionDetail detail;
        try
        {
            detail = await library.GetAsync(job.SessionId, cancellationToken);
        }
        catch (InfrastructureException error) when (error.StatusCode is 404 or 410)
        {
            await InterruptAsync(job, "AI_SOURCE_UNAVAILABLE", cancellationToken);
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        if (detail.Session.IsHidden || detail.Session.IsTrashed || !detail.Session.ProjectionReady || detail.Session.EndedAtUtc is null)
        {
            await InterruptAsync(job, "AI_SOURCE_UNAVAILABLE", cancellationToken);
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        if (job.Input is { PreparedSnapshot: false } input && manifests.Fingerprint(detail, configuration) != input.Fingerprint)
        {
            await InterruptAsync(job, "AI_SOURCE_UNAVAILABLE", cancellationToken);
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        return job;
    }

    private async Task<TranscodeWorker> RequireWorkerAsync(string workerId, CancellationToken cancellationToken)
    {
        var worker = await workers.RequireAsync(workerId, cancellationToken);
        if (worker.Kind != "AI")
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
        return worker;
    }

    private async Task RequireAudienceExecutionAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        try
        {
            await (audience ?? throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410)).RequireExecutionAsync(job, cancellationToken);
        }
        catch (InfrastructureException error) when (error.Code != "AI_LEASE_LOST" && (error.StatusCode is 403 or 404 or 409 or 410))
        {
            await InterruptAsync(job, "AI_SOURCE_UNAVAILABLE", cancellationToken);
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
    }

    internal static int AudienceExecutionVersion(AiAnalysisJob job) => job.InspectionEnabled
        ? AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION
        : job.AudienceInput?.ArchiveSources is not null ? AiAudiencePreferencesInput.ARCHIVE_EXECUTION_VERSION
            : job.AudienceCoordinator || job.AudienceParentId is not null ? AiAudiencePreferencesInput.SECTION_EXECUTION_VERSION : 2;

    private async Task<FileStream?> LockAudienceParentAsync(AiAnalysisJob job, CancellationToken cancellationToken) =>
        job.AudienceParentId is { } parentId ? await LockAsync(parentId, cancellationToken) : null;

    private async Task<AiAnalysisJob> RequireActiveAudienceParentAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        return await CurrentJobs.Find(value => value.Id == job.AudienceParentId && value.AudienceCoordinator && !value.CancelRequested && value.ErrorCode == null &&
            value.AudienceStopState == null && (value.State == "Queued" || value.State == "Running")).FirstOrDefaultAsync(cancellationToken)
            ?? throw AiErrors.CreateException("AI_LEASE_LOST", 409);
    }

    private async Task<string?> AudienceCallBudgetAsync(AiAnalysisJob parent, AiAnalysisJob job, CancellationToken cancellationToken)
    {
        var modelLimit = parent.Settings.MaxModelRequests;
        var toolLimit = parent.Settings.MaxToolCalls;
        if (modelLimit == 0 && toolLimit == 0)
        {
            return null;
        }

        var siblings = await CurrentJobs.Find(value => value.AudienceParentId == parent.Id && value.Id != job.Id)
            .Project(value => new { value.ModelRequests, value.ToolCalls, value.RequestInFlight }).ToListAsync(cancellationToken);
        var modelRequests = job.ModelRequests + siblings.Sum(value => (long)value.ModelRequests);
        var toolCalls = job.ToolCalls + siblings.Sum(value => (long)value.ToolCalls);
        var openRequests = siblings.Count(value => value.RequestInFlight);
        if (modelLimit > 0 && modelRequests - openRequests >= modelLimit || toolLimit > 0 && toolCalls >= toolLimit)
        {
            return AiCheckpointAcknowledgement.CALL_LIMIT_REACHED;
        }
        // A reserved model round may consume one tool call. Let it settle before deciding the budget has run out.
        return modelLimit > 0 && modelRequests >= modelLimit || toolLimit > 0 && toolCalls + openRequests >= toolLimit
            ? AiCheckpointAcknowledgement.CALL_CAPACITY_BUSY : null;
    }

    private static void ValidateAudienceRound(AiAnalysisJob job, AiExecutionState execution, AiAnalysisMemory? memory)
    {
        var unsettled = job.RequestInFlight || job.UnsettledModelRequest;
        var settlesRound = unsettled && !execution.RequestInFlight;
        var modelRequests = (long)job.ModelRequests + (execution.RequestInFlight ? 1 : 0);
        var maxToolCalls = (long)job.ToolCalls + (settlesRound ? 1 : 0);
        if (unsettled && execution.RequestInFlight || settlesRound && memory is null || execution.ModelRequests != modelRequests ||
            execution.ToolCalls < job.ToolCalls || execution.ToolCalls > maxToolCalls)
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
    }

    private static bool HasCompleteResult(AiAnalysisJob job) => job.Result.IsComplete && (job.Purpose switch
    {
        AiJobPurposes.OPERATIONS_QUESTION => job.Result.OperationsAnswer is { Text.Length: > 0, Clarification: null } answer &&
            answer.Text == job.OperationsQuestionDraft,
        AiJobPurposes.AUDIENCE_PREFERENCES => job.AudienceInput is { } input &&
            AiAudiencePreferencesValidation.IsValid(job.Result.AudiencePreferences, WithArchiveResultEvidence(job, input)),
        _ => job.Context.Segments.Count > 0 && job.Context.Segments.All(value => value.State is "Completed" or "ReviewedNoTopics" or "Empty")
    });

    private static void RequireIdentity(AiAnalysisJob job, string workerId, int attempt, string token)
    {
        if (job.WorkerId != workerId || job.Attempt != attempt || string.IsNullOrEmpty(token)
            || job.LeaseTokenHash != TranscodeWorkerService.SecretHash(token))
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
    }

    private static bool Repeated(AiAnalysisJob job, long sequence, string hash)
    {
        if (sequence == job.CheckpointSequence && sequence > 0)
        {
            if (job.CheckpointHash != hash)
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
            return true;
        }
        return false;
    }

    private async Task ValidateAsync(AiAnalysisJob job, AiExecutionState execution, long sequence, AiAnalysisMemory? memory,
        CancellationToken cancellationToken)
    {
        if (sequence != job.CheckpointSequence + 1 || execution.JobId != job.Id || execution.SessionId != job.SessionId
            || execution.Purpose != job.Purpose || execution.InspectionEnabled != job.InspectionEnabled || execution.Snapshot.SessionId != job.SessionId
            || execution.Snapshot.SourceFingerprint != job.Snapshot.SourceFingerprint
            || execution.Snapshot.StartedAtUtc != job.Snapshot.StartedAtUtc || execution.Snapshot.DurationMs != job.Snapshot.DurationMs
            || execution.Snapshot.RecordedDurationMs != job.Snapshot.RecordedDurationMs || execution.Snapshot.Title != job.Snapshot.Title
            || execution.Snapshot.TranslationPattern != job.Snapshot.TranslationPattern
            || execution.Result.JobId != job.Id || execution.Result.SessionId != job.SessionId || execution.Result.Purpose != job.Purpose
            || execution.Result.SourceFingerprint != job.Snapshot.SourceFingerprint || execution.Result.Model != job.Settings.Model
            || Hash(execution.Settings) != Hash(AiExecutionMapper.ToSettings(job.Settings))
            || execution.TokenBudget != job.TokenBudget || !double.IsFinite(execution.Progress)
            || execution.PromptTokens < 0 || execution.CompletionTokens < 0 || execution.EstimatedTokens < 0 || execution.ReservedTokens < 0
            || execution.ModelRequests < 0 || execution.RequestRetries < 0 || execution.ToolCalls < 0
            || job.ReportOnlyRecovery && (execution.RequestInFlight || execution.ModelRequests > job.ModelRequests))
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        if (job.Purpose == AiJobPurposes.OPERATIONS_QUESTION)
        {
            await ValidateQuestionResultAsync(job, execution, cancellationToken);
            return;
        }
        if (job.Purpose != AiJobPurposes.AUDIENCE_PREFERENCES)
        {
            return;
        }
        if (execution.Result.Topics.Count != 0 || execution.Result.LiveMarkers.Count != 0)
        {
            throw AiErrors.CreateException("AI_AUDIENCE_RESULT_INVALID", 409);
        }
        if (execution.Result.AudiencePreferences is { } preferences)
        {
            await ValidateAudienceResultAsync(job, preferences, memory, cancellationToken);
        }
    }

    private async Task ValidateAudienceResultAsync(AiAnalysisJob job, AiAudiencePreferencesResult result, AiAnalysisMemory? memory,
        CancellationToken cancellationToken)
    {
        if (job.AudienceInput is not { } input)
        {
            throw AiErrors.CreateException("AI_AUDIENCE_RESULT_INVALID", 409);
        }
        if (input.ArchiveSources is not null && result.Findings is { } findings)
        {
            var fixedIds = input.Evidence.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var requiredIds = findings.Where(finding => finding?.EvidenceIds is not null).SelectMany(finding => finding.EvidenceIds)
                .Where(id => !fixedIds.Contains(id)).ToHashSet(StringComparer.Ordinal);
            var reported = memory?.AudienceSection?.ArchiveEvidence;
            if (job.InspectionEnabled)
            {
                var delivered = (reported ?? job.AudienceResultEvidence.Select(item => item with { Text = "" }))
                    .Where(item => item is { Text.Length: 0 } && requiredIds.Contains(item.Id)).ToHashSet();
                var canViewAnalytics = requiredIds.Count > 0 && audience is not null &&
                    await audience.CanViewSessionAnalyticsAsync(job.OwnerId, cancellationToken);
                var returned = await ToolReceipts.ReadEvidenceAsync(job.Id, requiredIds, canViewAnalytics, cancellationToken);
                job.AudienceResultEvidence = returned.Where(item => delivered.Contains(item with { Text = "" }))
                    .DistinctBy(item => item.Id, StringComparer.Ordinal).ToList();
            }
            else
            {
                var returned = job.AudienceArchiveReads.SelectMany(receipt => receipt.Page.Items).ToLookup(item => item.Id, StringComparer.Ordinal);
                job.AudienceResultEvidence = (reported ?? job.AudienceResultEvidence)
                    .Where(item => item is not null && requiredIds.Contains(item.Id) && returned[item.Id].Contains(item))
                    .DistinctBy(item => item.Id, StringComparer.Ordinal).ToList();
            }
        }
        if (!AiAudiencePreferencesValidation.IsValid(result, WithArchiveResultEvidence(job, input)))
        {
            throw AiErrors.CreateException("AI_AUDIENCE_RESULT_INVALID", 409);
        }
    }

    private static AiAudiencePreferencesInput WithArchiveResultEvidence(AiAnalysisJob job, AiAudiencePreferencesInput input) =>
        job.AudienceResultEvidence.Count == 0 ? input : input with { Evidence = [.. input.Evidence, .. job.AudienceResultEvidence] };

    private static void Apply(AiAnalysisJob job, AiExecutionState execution)
    {
        var incoming = AiExecutionMapper.ToJob(execution);
        var path = job.Context.ConversationPath;
        job.Context = incoming.Context;
        job.Context.ConversationPath = path;
        job.Snapshot = incoming.Snapshot;
        job.Snapshot.EvidenceRelativePath = job.Input?.PreparedSnapshot == true ? job.SourcePaths.FirstOrDefault() ?? "" : "";
        job.Result = incoming.Result;
        job.Progress = Math.Clamp(incoming.Progress, 0, 100);
        job.ErrorCode = incoming.ErrorCode;
        job.PromptTokens = incoming.PromptTokens;
        job.CompletionTokens = incoming.CompletionTokens;
        job.EstimatedTokens = incoming.EstimatedTokens;
        job.ReservedTokens = incoming.ReservedTokens;
        job.ModelRequests = incoming.ModelRequests;
        job.RequestRetries = incoming.RequestRetries;
        job.ToolCalls = incoming.ToolCalls;
        job.RequestInFlight = incoming.RequestInFlight;
        if (!job.RequestInFlight)
        {
            job.UnsettledModelRequest = false;
            job.UnsettledReservedTokens = 0;
        }
        job.LastProgressAtUtc = DateTime.UtcNow;
    }

    private async Task<AiAnalysisJob> CommitCheckpointAsync(AiAnalysisJob job, FilterDefinition<AiAnalysisJob> expected, long sequence,
        string hash, AiAnalysisMemory? memory, bool completing, bool writeStages, CancellationToken cancellationToken)
    {
        var previousPath = job.Context.ConversationPath;
        var candidate = await SaveMemoryAsync(job, memory, sequence, cancellationToken);
        var update = WriteReservation(job).Set(value => value.Context, job.Context).Set(value => value.Result, job.Result)
            .Set(value => value.Snapshot, job.Snapshot).Set(value => value.Progress, job.Progress).Set(value => value.ErrorCode, job.ErrorCode)
            .Set(value => value.PromptTokens, job.PromptTokens).Set(value => value.CompletionTokens, job.CompletionTokens)
            .Set(value => value.ModelRequests, job.ModelRequests).Set(value => value.RequestRetries, job.RequestRetries).Set(value => value.ToolCalls, job.ToolCalls)
            .Set(value => value.ReportOnlyRecovery, job.ReportOnlyRecovery).Set(value => value.LastProgressAtUtc, job.LastProgressAtUtc)
            .Set(value => value.CheckpointSequence, sequence).Set(value => value.CheckpointHash, hash);
        if (job.AudienceInput?.ArchiveSources is not null)
        {
            update = update.Set(value => value.AudienceResultEvidence, job.AudienceResultEvidence);
        }
        if (completing)
        {
            update = update.Set(value => value.State, job.State).Set(value => value.PublicationStarted, job.PublicationStarted);
            if (!job.PublicationStarted)
            {
                update = EndLease(update, job);
            }
            if (writeStages)
            {
                update = update.Set(value => value.Stages, job.Stages);
            }
        }

        AiAnalysisJob? observed = null;
        bool committed;
        try
        {
            committed = await TryUpdateAsync(job, expected & AiJobStateUpdates.ValidLease, update, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is MongoException or TimeoutException or OperationCanceledException)
        {
            observed = await FindCurrentAsync(job.Id, cancellationToken);
            if (observed is null || observed.ExecutionRevision <= job.ExecutionRevision)
            {
                throw;
            }
            committed = false;
        }

        if (!committed)
        {
            if (candidate is not null)
            {
                DeleteMemory(observed?.Context.ConversationPath == candidate ? previousPath : candidate);
            }
            var current = observed ?? await ReadJobAsync(job.Id, cancellationToken);
            if (current.Attempt != job.Attempt || current.WorkerId != job.WorkerId || current.LeaseTokenHash != job.LeaseTokenHash ||
                !completing && (current.State != "Running" || current.LeaseUntilUtc is null || current.LeaseUntilUtc <= DateTime.UtcNow ||
                    current.CancelRequested || current.PublicationStarted))
            {
                throw AiErrors.CreateException("AI_LEASE_LOST", 409);
            }
            if (!Repeated(current, sequence, hash))
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
            if (!completing && current.AudienceParentId is not null)
            {
                await RequireActiveAudienceParentAsync(current, cancellationToken);
            }
            return current;
        }

        if (candidate is not null)
        {
            DeleteMemory(previousPath);
        }
        job.CheckpointSequence = sequence;
        job.CheckpointHash = hash;
        await PublishStatusAsync(job, cancellationToken);
        return job;
    }

    private async Task<string?> SaveMemoryAsync(AiAnalysisJob job, AiAnalysisMemory? memory, long sequence, CancellationToken cancellationToken)
    {
        if (memory is null)
        {
            return null;
        }
        if (memory.JobId != job.Id || memory.SessionId != job.SessionId || memory.Version < 0)
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        var name = $"{job.Attempt.ToString(CultureInfo.InvariantCulture)}-{sequence.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}.json";
        var relative = Path.Combine("ai", "contexts", job.Id, name);
        await JsonFiles.WriteAsync(MediaPaths.Resolve(paths.DataDirectory, relative), memory, cancellationToken);
        job.Context.ConversationPath = relative;
        job.Context.ConversationVersion = memory.Version;
        return relative;
    }

    private async Task<AiAnalysisJob> PublishPendingAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        if (!job.PublicationStarted || job.State != "Running")
        {
            return job;
        }
        var expected = AiJobStateUpdates.Current(job);
        try
        {
            var id = await liveMarkers.PublishAsync(job, cancellationToken);
            job.LiveMarkerFileId = id;
            job.Result.LiveMarkerFileId = id;
            job.State = "Completed";
            job.Context.Phase = "Completed";
            job.Progress = 100;
        }
        catch (Exception error) when (error is InfrastructureException or IOException or InvalidDataException)
        {
            job.State = "Failed";
            job.ErrorCode = "AI_LIVE_MARKER_SAVE_FAILED";
            job.Result.IsComplete = false;
            job.Result.CompletedAtUtc = null;
            job.LiveMarkerFileId = null;
            job.Result.LiveMarkerFileId = null;
        }
        Finalize(job);
        var update = TerminalUpdate(job).Set(value => value.Context.Phase, job.Context.Phase)
            .Set(value => value.LiveMarkerFileId, job.LiveMarkerFileId).Set(value => value.Progress, job.Progress);
        return await UpdateStatusAsync(job, expected, update, cancellationToken) ? job : await ReadJobAsync(job.Id, cancellationToken);
    }

    private async Task<bool> InterruptAsync(AiAnalysisJob job, string code, CancellationToken cancellationToken,
        FilterDefinition<AiAnalysisJob>? expected = null)
    {
        if (job.PublicationStarted)
        {
            return false;
        }
        expected ??= AiJobStateUpdates.Current(job);
        var finishedAt = DateTime.UtcNow;
        var update = Updates.Set(value => value.State, "Interrupted").Set(value => value.ErrorCode, code)
            .Set(value => value.Result.IsComplete, false).Set(value => value.Result.CompletedAtUtc, null)
            .Set(value => value.ActiveKey, null).Set(value => value.LeaseUntilUtc, null).Set(value => value.FinishedAtUtc, finishedAt);
        if (job.RequestInFlight)
        {
            update = update.Set(value => value.UnsettledModelRequest, true).Set(value => value.UnsettledReservedTokens, job.ReservedTokens)
                .Set(value => value.EstimatedTokens, job.EstimatedTokens + job.ReservedTokens)
                .Set(value => value.ReservedTokens, 0).Set(value => value.RequestInFlight, false);
        }
        if (!await UpdateStatusAsync(job, expected, update, cancellationToken))
        {
            return false;
        }
        job.State = "Interrupted";
        job.ErrorCode = code;
        job.FinishedAtUtc = finishedAt;
        await OperationsAudienceAnalysisDiagnostics.RecordPartStopAsync(events, job, cancellationToken);
        return true;
    }

    private static void Finalize(AiAnalysisJob job)
    {
        if (job.RequestInFlight)
        {
            job.UnsettledModelRequest = true;
            job.UnsettledReservedTokens = job.ReservedTokens;
            job.EstimatedTokens += job.ReservedTokens;
            job.ReservedTokens = 0;
            job.RequestInFlight = false;
        }
        job.ActiveKey = null;
        job.LeaseOwner = null;
        job.LeaseUntilUtc = null;
        job.FinishedAtUtc = DateTime.UtcNow;
    }

    private static UpdateDefinition<AiAnalysisJob> WriteReservation(AiAnalysisJob job) =>
        Updates.Set(value => value.UnsettledModelRequest, job.UnsettledModelRequest).Set(value => value.UnsettledReservedTokens, job.UnsettledReservedTokens)
            .Set(value => value.EstimatedTokens, job.EstimatedTokens).Set(value => value.ReservedTokens, job.ReservedTokens)
            .Set(value => value.RequestInFlight, job.RequestInFlight);

    private static UpdateDefinition<AiAnalysisJob> EndLease(UpdateDefinition<AiAnalysisJob> update, AiAnalysisJob job) =>
        update.Set(value => value.ActiveKey, job.ActiveKey).Set(value => value.LeaseOwner, job.LeaseOwner)
            .Set(value => value.LeaseUntilUtc, job.LeaseUntilUtc).Set(value => value.FinishedAtUtc, job.FinishedAtUtc);

    private static UpdateDefinition<AiAnalysisJob> TerminalUpdate(AiAnalysisJob job) =>
        EndLease(WriteReservation(job).Set(value => value.State, job.State).Set(value => value.ErrorCode, job.ErrorCode)
            .Set(value => value.Result, job.Result), job);

    private async Task<bool> TryUpdateAsync(AiAnalysisJob job, FilterDefinition<AiAnalysisJob> expected,
        UpdateDefinition<AiAnalysisJob> update, CancellationToken cancellationToken)
    {
        var changed = await Jobs.UpdateOneAsync(expected, AiJobStateUpdates.Advance(update), cancellationToken: cancellationToken);
        if (changed.MatchedCount == 0)
        {
            return false;
        }
        job.ExecutionRevision++;
        return true;
    }

    private async Task<bool> UpdateStatusAsync(AiAnalysisJob job, FilterDefinition<AiAnalysisJob> expected,
        UpdateDefinition<AiAnalysisJob> update, CancellationToken cancellationToken)
    {
        if (!await TryUpdateAsync(job, expected, update, cancellationToken))
        {
            return false;
        }
        await PublishStatusAsync(job, cancellationToken);
        return true;
    }

    private async Task PublishStatusAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        if (job.Purpose is not (AiJobPurposes.AUDIENCE_PREFERENCES or AiJobPurposes.OPERATIONS_QUESTION))
        {
            await publisher.PublishAsync("ai-analysis", job.SessionId, cancellationToken: cancellationToken);
        }
    }

    private void DeleteMemory(string? relative)
    {
        if (string.IsNullOrEmpty(relative))
        {
            return;
        }
        try
        {
            File.Delete(MediaPaths.Resolve(paths.DataDirectory, relative));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InfrastructureException)
        {
        }
    }

    private async Task<AiAnalysisJob> ReadJobAsync(string id, CancellationToken cancellationToken) =>
        await FindCurrentAsync(id, cancellationToken)
        ?? throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);

    private async Task<AiAnalysisJob?> FindCurrentAsync(string id, CancellationToken cancellationToken) =>
        await CurrentJobs.Find(value => value.Id == id).FirstOrDefaultAsync(cancellationToken);

    private static FilterDefinition<AiAnalysisJob> CheckpointFence(AiAnalysisJob job)
    {
        if (job.PublicationStarted)
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
        var sequence = Filters.Eq(value => value.CheckpointSequence, job.CheckpointSequence);
        if (job.CheckpointSequence == 0)
        {
            sequence |= Filters.Exists(value => value.CheckpointSequence, false);
        }
        return AiJobStateUpdates.Current(job) & sequence;
    }

    private Task<FileStream> LockAsync(string jobId, CancellationToken cancellationToken) =>
        LockJobAsync(paths, jobId, cancellationToken);

    internal static Task<FileStream> LockJobAsync(IAppPaths paths, string jobId, CancellationToken cancellationToken) =>
        MediaJobExecutionLock.AcquireAsync(paths, "ai-" + TranscodeAssetRegistry.Hash(jobId), cancellationToken);

    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, WorkerProtocol.JsonOptions)));
}
