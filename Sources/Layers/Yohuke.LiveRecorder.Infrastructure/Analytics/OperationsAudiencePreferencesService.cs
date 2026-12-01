using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>固定当前运营报表的 AI 证据并管理发起人有权读取的独立任务。</summary>
public sealed class OperationsAudiencePreferencesService
{
    private readonly IMongoContext context;
    private readonly ISettingsStore settingsStore;
    private readonly OperationsAnalyticsReportService reports;
    private readonly OperationsAnalyticsAiEvidenceBuilder evidenceBuilder;
    private readonly OperationsAudienceArchiveReader archiveReader;
    private readonly OperationsAudienceSessionInspection? sessionInspection;
    private readonly TimeProvider timeProvider;
    private readonly OperationsAudiencePreferencesCoordinator coordinator;

    internal OperationsAudiencePreferencesService(IMongoContext context, IAppPaths paths, ISettingsStore settingsStore,
        OperationsAnalyticsReportService reports, OperationsAnalyticsAiEvidenceBuilder evidenceBuilder, OperationsAudienceArchiveReader archiveReader,
        TimeProvider timeProvider, TaskEventLogStore? events, OperationsAudienceSessionInspection? sessionInspection = null)
    {
        this.context = context;
        this.settingsStore = settingsStore;
        this.reports = reports;
        this.evidenceBuilder = evidenceBuilder;
        this.archiveReader = archiveReader;
        this.sessionInspection = sessionInspection;
        this.timeProvider = timeProvider;
        coordinator = new(context, paths, settingsStore, reports, timeProvider, events);
    }

    private IMongoCollection<AiAnalysisJob> Jobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");

    /// <summary>返回所选快照和受众范围下最近一次任务。</summary>
    public async Task<AiAudiencePreferencesStatus> LatestAsync(string reportId, string ownerId, string? uid, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        var (_, report) = await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken, allowStaleSnapshot);
        var subject = ResolveSubject(report.Query.Uid, uid, allowLegacyUser: true);
        var job = await Jobs.Find(Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Eq(value => value.AudienceUid, subject))
            .SortByDescending(value => value.CreatedAtUtc).ThenByDescending(value => value.Id).FirstOrDefaultAsync(cancellationToken);
        return await ViewAsync(report, job, cancellationToken);
    }

    /// <summary>读取某个确属发起账号和报表的任务。</summary>
    public async Task<AiAudiencePreferencesStatus> ReadAsync(string reportId, string ownerId, string id, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        var (_, report) = await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken, allowStaleSnapshot);
        var job = await RequireJobAsync(reportId, ownerId, id, cancellationToken);
        if (report.Query.Uid is { } subject && job.AudienceUid != subject)
        {
            throw AiErrors.CreateException("AI_JOB_NOT_FOUND", 404);
        }
        return await ViewAsync(report, job, cancellationToken);
    }

    /// <summary>准备有限证据并在 AI 共享调度队列中创建受众偏好任务。</summary>
    public async Task<AiAudiencePreferencesStatus> CreateAsync(string reportId, string ownerId, string ownerName, string? uid,
        string language, bool force, CancellationToken cancellationToken)
    {
        await using var reportLock = await reports.LockAsync(reportId, cancellationToken);
        var (reportJob, report) = await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken);
        var subject = ResolveSubject(report.Query.Uid, uid, allowLegacyUser: false);
        var activeKey = ActiveKey(ownerId, reportId, subject);
        var settings = (await settingsStore.GetAsync(cancellationToken)).Ai;
        AiAnalysisPolicy.Validate(settings);
        if (!settings.Enabled)
        {
            throw AiErrors.CreateException("AI_DISABLED", 409);
        }
        await AiAnalysisService.EnsureIndexesAsync(Jobs, cancellationToken);
        var existing = await Jobs.Find(value => value.ActiveKey == activeKey).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return await ViewAsync(report, existing, cancellationToken);
        }
        var locale = language is "zh-CN" or "en-US" or "ja-JP" ? language : "zh-CN";
        var identity = AiArchiveDataSource.Identity(report.Fingerprint, settings,
            AiJobPurposes.AUDIENCE_PREFERENCES + ":SessionInspection:" + locale + ":" + reportJob.IndexSha256);
        if (!force && await Jobs.Find(Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Where(value =>
                value.AudienceUid == subject && value.Identity == identity && value.State == "Completed"))
                .SortByDescending(value => value.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken) is { } saved)
        {
            return await ViewAsync(report, saved, cancellationToken);
        }

        var preparationStartedAt = timeProvider.GetUtcNow().UtcDateTime;
        var preparationStarted = timeProvider.GetTimestamp();
        var evidence = await evidenceBuilder.BuildAsync(reportJob, report, subject, locale, cancellationToken, inspectionEnabled: true);
        await reports.RequireVersionAsync(reportId, ownerId, report.Fingerprint, cancellationToken, reportJob.IndexSha256, subject);
        var preparationFinishedAt = timeProvider.GetUtcNow().UtcDateTime;
        var preparationElapsed = timeProvider.GetElapsedTime(preparationStarted);
        var configuration = AiSettingsSecrets.Redact(settings);
        configuration.HasApiKey = false;
        var job = new AiAnalysisJob
        {
            OwnerId = ownerId, OwnerName = ownerName,
            OperationsReportId = reportId, AudienceUid = subject, AudienceInput = evidence,
            InspectionEnabled = evidence.InspectionEnabled,
            AudienceCoordinator = true, AudienceReportArtifactSha256 = reportJob.IndexSha256,
            Purpose = AiJobPurposes.AUDIENCE_PREFERENCES, ActiveKey = activeKey, Identity = identity,
            Provenance = TaskProvenance.User(ownerId, ownerName), Settings = configuration,
            CreatedAtUtc = preparationStartedAt,
            Stages = OperationsAudiencePreferencesStages.Prepared(preparationStartedAt, preparationFinishedAt, preparationElapsed),
            CredentialFingerprint = AiSettingsSecrets.Fingerprint(settings), TokenBudget = settings.MinimumTokens,
            Input = new() { Fingerprint = report.Fingerprint, Title = reportJob.Title },
            Snapshot = new() { Title = reportJob.Title, SourceFingerprint = report.Fingerprint, EvidenceCount = evidence.Evidence.Count }
        };
        job.Result = new()
        {
            JobId = job.Id, Purpose = job.Purpose, SourceFingerprint = report.Fingerprint, Model = configuration.Model
        };
        try
        {
            await Jobs.InsertOneAsync(job, cancellationToken: cancellationToken);
        }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            job = await Jobs.Find(value => value.ActiveKey == activeKey).FirstOrDefaultAsync(cancellationToken)
                ?? throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        return await ViewAsync(report, job, cancellationToken);
    }

    /// <summary>取消发起账号的任务，租约续期将通知独立节点停止执行。</summary>
    public async Task CancelAsync(string reportId, string ownerId, string id, CancellationToken cancellationToken)
    {
        var job = await RequireJobAsync(reportId, ownerId, id, cancellationToken);
        if (job.AudienceCoordinator)
        {
            await coordinator.CancelAsync(job.Id, cancellationToken);
            return;
        }
        var own = Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Eq(value => value.Id, id);
        await AiJobStateUpdates.RequestCancellationAsync(Jobs, own, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }

    internal Task RequireExecutionAsync(AiAnalysisJob job, CancellationToken cancellationToken) =>
        coordinator.RequireExecutionAsync(job, cancellationToken);

    internal async Task<AiAudienceArchivePage> ReadArchiveAsync(AiAnalysisJob job, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, CancellationToken cancellationToken)
    {
        var input = await ReadFixedReportInputAsync(job, cancellationToken);
        return input is null ? new() { Error = "AI_SOURCE_UNAVAILABLE" }
            : await archiveReader.ReadAsync(input, source, query, job.OwnerId, job.AudienceUid, job.AudienceInput!.Language,
                cancellationToken, restrictSubject: job.InspectionEnabled);
    }

    internal async Task<bool> IsArchiveRevisionCurrentAsync(AiAnalysisJob job, AiAudienceArchiveSource source, string kind,
        string revision, CancellationToken cancellationToken)
    {
        var input = await ReadFixedReportInputAsync(job, cancellationToken);
        return input is not null && await archiveReader.IsRevisionCurrentAsync(input, source, job.OwnerId, kind, revision, cancellationToken);
    }

    internal async Task<AiSessionInspectionPage> InspectSessionAsync(AiAnalysisJob job, AiSessionInspectionQuery query,
        CancellationToken cancellationToken)
    {
        var input = await ReadFixedReportInputAsync(job, cancellationToken);
        if (input is null || sessionInspection is null || InspectionScope(job) is not { } parentId ||
            job.AudienceInput?.ArchiveSources is not { } sources)
        {
            return new() { Error = "AI_SOURCE_UNAVAILABLE" };
        }
        var canViewAnalytics = query.Kind == AiSessionInspectionQuery.METRICS &&
            await CanViewSessionAnalyticsAsync(job.OwnerId, cancellationToken);
        return await sessionInspection.ReadAsync(parentId, input, sources, job.AudienceUid, query, canViewAnalytics, cancellationToken);
    }

    internal async Task<bool> IsHotspotRevisionCurrentAsync(AiAnalysisJob job, string revision, CancellationToken cancellationToken)
    {
        var input = await ReadFixedReportInputAsync(job, cancellationToken);
        return input is not null && sessionInspection is not null && InspectionScope(job) is { } parentId &&
            job.AudienceInput?.ArchiveSources is { } sources &&
            await sessionInspection.IsCurrentHotspotRevisionAsync(parentId, input, sources, job.AudienceUid, revision, cancellationToken);
    }

    private static string? InspectionScope(AiAnalysisJob job) => job.Purpose == AiJobPurposes.OPERATIONS_QUESTION ? job.Id : job.AudienceParentId;

    internal async Task<bool> CanViewSessionAnalyticsAsync(string ownerId, CancellationToken cancellationToken)
    {
        var account = await context.Collection<UserAccount>("users").Find(user => user.Id == ownerId && user.Status == "Active")
            .FirstOrDefaultAsync(cancellationToken);
        return account is not null && (account.Role == "Admin" || account.Permissions.Contains(PermissionIds.VIEW_ANALYTICS));
    }

    private async Task<OperationsAnalyticsReportInput?> ReadFixedReportInputAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        var report = await reports.RequireOwnedAsync(job.OperationsReportId!, job.OwnerId, cancellationToken);
        if (report.State != "Completed" || report.Fingerprint != job.Snapshot.SourceFingerprint ||
            report.IndexSha256 != job.AudienceReportArtifactSha256 || report.ReportQuery?.Uid is { } subject && job.AudienceUid != subject)
        {
            return null;
        }
        return await reports.ReadInputAsync(report, cancellationToken);
    }

    internal Task ReconcileAsync(CancellationToken cancellationToken) => coordinator.ReconcileAsync(cancellationToken);

    internal static string ActiveKey(AiAnalysisJob job) => job.AudienceParentId is null
        ? ActiveKey(job.OwnerId, job.OperationsReportId ?? "", job.AudienceUid)
        : AiJobPurposes.AUDIENCE_PREFERENCES + ":Part:" + job.Id;

    private async Task<AiAudiencePreferencesStatus> ViewAsync(OperationsAnalyticsReport report, AiAnalysisJob? job,
        CancellationToken cancellationToken)
    {
        var settings = (await settingsStore.GetAsync(cancellationToken)).Ai;
        var seenAfter = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-30);
        var executionVersion = job is { State: "Queued" or "Running" }
            ? AiJobExecutionService.AudienceExecutionVersion(job) : AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION;
        var available = await context.Collection<TranscodeWorker>("transcodeWorkers").Find(worker => worker.Kind == "AI" && worker.Enabled &&
            worker.Capabilities.AiExecutionVersion >= executionVersion && worker.LastSeenAtUtc >= seenAfter && worker.ConfigurationError == null &&
            worker.AppliedConfigurationRevision == worker.ConfigurationRevision && worker.Configuration.TempDirectory != "").AnyAsync(cancellationToken);
        var summary = job is null ? null : AiAnalysisJobSummary.From(job) with { Stages = TaskSummaryMapper.PublicAiStages(job) };
        var result = job is { State: "Completed" } ? job.Result.AudiencePreferences : null;
        var identifiers = result?.Findings.SelectMany(finding => finding.EvidenceIds).ToHashSet(StringComparer.Ordinal);
        var evidence = identifiers is null ? null : job!.AudienceInput?.Evidence.Concat(job.AudienceResultEvidence)
            .Where(item => identifiers.Contains(item.Id)).ToArray();
        return new(settings.Enabled, available, summary, result, evidence)
        {
            RoomAliases = job?.AudienceInput is { } input ? OperationsAnalyticsAiEvidenceMetrics.DisplayRoomAliases(report, input.Language) : []
        };
    }

    private async Task<AiAnalysisJob> RequireJobAsync(string reportId, string ownerId, string id, CancellationToken cancellationToken) =>
        await Jobs.Find(Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Eq(value => value.Id, id))
            .FirstOrDefaultAsync(cancellationToken) ?? throw AiErrors.CreateException("AI_JOB_NOT_FOUND", 404);

    private static FilterDefinition<AiAnalysisJob> Owned(string reportId, string ownerId) => Builders<AiAnalysisJob>.Filter.Where(value =>
        value.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && value.OperationsReportId == reportId && value.OwnerId == ownerId &&
        value.AudienceParentId == null);

    private static string? ResolveSubject(string? reportUid, string? requestedUid, bool allowLegacyUser)
    {
        var requested = requestedUid is null ? null : OperationsAnalyticsParametersPolicy.NormalizeUid(requestedUid);
        if (requested is not null && (reportUid is null ? !allowLegacyUser : requested != reportUid))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return reportUid ?? requested;
    }

    private static string ActiveKey(string ownerId, string reportId, string? uid) =>
        AiJobPurposes.AUDIENCE_PREFERENCES + ":" + ownerId + ":" + reportId + ":" + (uid ?? "group");
}
