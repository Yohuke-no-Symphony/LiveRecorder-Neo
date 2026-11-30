using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>固定当前运营报表的 AI 证据并管理发起人有权读取的独立任务。</summary>
public sealed class OperationsAudiencePreferencesService
{
    private readonly IMongoContext context;
    private readonly IAppPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly OperationsAnalyticsReportService reports;
    private readonly OperationsAnalyticsAiEvidenceBuilder evidenceBuilder;
    private readonly TimeProvider timeProvider;

    internal OperationsAudiencePreferencesService(IMongoContext context, IAppPaths paths, ISettingsStore settingsStore,
        OperationsAnalyticsReportService reports, OperationsAnalyticsAiEvidenceBuilder evidenceBuilder, TimeProvider timeProvider)
    {
        this.context = context;
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.reports = reports;
        this.evidenceBuilder = evidenceBuilder;
        this.timeProvider = timeProvider;
    }

    private IMongoCollection<AiAnalysisJob> Jobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");

    /// <summary>返回所选快照和受众范围下最近一次任务。</summary>
    public async Task<AiAudiencePreferencesStatus> LatestAsync(string reportId, string ownerId, string? uid, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken, allowStaleSnapshot);
        var subject = NormalizeUid(uid);
        var job = await Jobs.Find(Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Eq(value => value.AudienceUid, subject))
            .SortByDescending(value => value.CreatedAtUtc).ThenByDescending(value => value.Id).FirstOrDefaultAsync(cancellationToken);
        return await ViewAsync(job, cancellationToken);
    }

    /// <summary>读取某个确属发起账号和报表的任务。</summary>
    public async Task<AiAudiencePreferencesStatus> ReadAsync(string reportId, string ownerId, string id, CancellationToken cancellationToken,
        bool allowStaleSnapshot = false)
    {
        await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken, allowStaleSnapshot);
        return await ViewAsync(await RequireJobAsync(reportId, ownerId, id, cancellationToken), cancellationToken);
    }

    /// <summary>准备有限证据并在 AI 共享调度队列中创建受众偏好任务。</summary>
    public async Task<AiAudiencePreferencesStatus> CreateAsync(string reportId, string ownerId, string ownerName, string? uid,
        string language, bool force, CancellationToken cancellationToken)
    {
        var subject = NormalizeUid(uid);
        var activeKey = ActiveKey(ownerId, reportId, subject);
        await using var creation = await MediaJobExecutionLock.AcquireAsync(paths, "audience-create-" + Hash(activeKey), cancellationToken);
        await using var reportLock = await reports.LockAsync(reportId, cancellationToken);
        var (reportJob, report) = await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken);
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
            return await ViewAsync(existing, cancellationToken);
        }
        var locale = language is "zh-CN" or "en-US" or "ja-JP" ? language : "zh-CN";
        var identity = AiArchiveDataSource.Identity(report.Fingerprint, settings, AiJobPurposes.AUDIENCE_PREFERENCES + ":" + locale);
        if (!force && await Jobs.Find(Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Where(value =>
                value.AudienceUid == subject && value.Identity == identity && value.State == "Completed"))
                .SortByDescending(value => value.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken) is { } saved)
        {
            return await ViewAsync(saved, cancellationToken);
        }

        var evidence = await evidenceBuilder.BuildAsync(reportJob, report, subject, locale, cancellationToken);
        await reports.RequireVersionAsync(reportId, ownerId, report.Fingerprint, cancellationToken);
        var configuration = AiSettingsSecrets.Redact(settings);
        configuration.HasApiKey = false;
        var job = new AiAnalysisJob
        {
            OwnerId = ownerId, OwnerName = ownerName,
            OperationsReportId = reportId, AudienceUid = subject, AudienceInput = evidence,
            Purpose = AiJobPurposes.AUDIENCE_PREFERENCES, ActiveKey = activeKey, Identity = identity,
            Provenance = TaskProvenance.User(ownerId, ownerName), Settings = configuration,
            CreatedAtUtc = timeProvider.GetUtcNow().UtcDateTime,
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
        return await ViewAsync(job, cancellationToken);
    }

    /// <summary>取消发起账号的任务，租约续期将通知独立节点停止执行。</summary>
    public async Task CancelAsync(string reportId, string ownerId, string id, CancellationToken cancellationToken)
    {
        await RequireJobAsync(reportId, ownerId, id, cancellationToken);
        var own = Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Eq(value => value.Id, id);
        var updates = Builders<AiAnalysisJob>.Update;
        var queued = await Jobs.UpdateOneAsync(own & Builders<AiAnalysisJob>.Filter.Eq(value => value.State, "Queued"),
            updates.Set(value => value.CancelRequested, true).Set(value => value.State, "Cancelled").Set(value => value.ActiveKey, null)
                .Set(value => value.ErrorCode, "AI_CANCELLED").Set(value => value.FinishedAtUtc, timeProvider.GetUtcNow().UtcDateTime),
            cancellationToken: cancellationToken);
        if (queued.MatchedCount == 0)
        {
            await Jobs.UpdateOneAsync(own & Builders<AiAnalysisJob>.Filter.Eq(value => value.State, "Running"),
                updates.Set(value => value.CancelRequested, true), cancellationToken: cancellationToken);
        }
    }

    internal async Task RequireExecutionAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        var account = await context.Collection<UserAccount>("users").Find(value => value.Id == job.OwnerId && value.Status == "Active")
            .FirstOrDefaultAsync(cancellationToken);
        if (account is null || account.Role != "Admin" &&
            (!account.Permissions.Contains(PermissionIds.VIEW_RECORDINGS) || !account.Permissions.Contains(PermissionIds.VIEW_OPERATIONS_ANALYTICS) ||
             !account.Permissions.Contains(PermissionIds.GENERATE_ANALYTICS)) ||
            job.OperationsReportId is not { Length: > 0 } reportId || job.AudienceInput is null)
        {
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        await reports.RequireVersionAsync(reportId, job.OwnerId, job.Snapshot.SourceFingerprint, cancellationToken);
    }

    internal static string ActiveKey(AiAnalysisJob job) => ActiveKey(job.OwnerId, job.OperationsReportId ?? "", job.AudienceUid);

    private async Task<AiAudiencePreferencesStatus> ViewAsync(AiAnalysisJob? job, CancellationToken cancellationToken)
    {
        var settings = (await settingsStore.GetAsync(cancellationToken)).Ai;
        var seenAfter = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-30);
        var available = await context.Collection<TranscodeWorker>("transcodeWorkers").Find(worker => worker.Kind == "AI" && worker.Enabled &&
            worker.Capabilities.AiExecutionVersion >= 2 && worker.LastSeenAtUtc >= seenAfter && worker.ConfigurationError == null &&
            worker.AppliedConfigurationRevision == worker.ConfigurationRevision && worker.Configuration.TempDirectory != "").AnyAsync(cancellationToken);
        var summary = job is null ? null : AiAnalysisJobSummary.From(job) with { Stages = TaskSummaryMapper.PublicAiStages(job) };
        var result = job is { State: "Completed" } ? job.Result.AudiencePreferences : null;
        var identifiers = result?.Findings.SelectMany(finding => finding.EvidenceIds).ToHashSet(StringComparer.Ordinal);
        var evidence = identifiers is null ? null : job!.AudienceInput?.Evidence.Where(item => identifiers.Contains(item.Id)).ToArray();
        return new(settings.Enabled, available, summary, result, evidence);
    }

    private async Task<AiAnalysisJob> RequireJobAsync(string reportId, string ownerId, string id, CancellationToken cancellationToken) =>
        await Jobs.Find(Owned(reportId, ownerId) & Builders<AiAnalysisJob>.Filter.Eq(value => value.Id, id))
            .FirstOrDefaultAsync(cancellationToken) ?? throw AiErrors.CreateException("AI_JOB_NOT_FOUND", 404);

    private static FilterDefinition<AiAnalysisJob> Owned(string reportId, string ownerId) => Builders<AiAnalysisJob>.Filter.Where(value =>
        value.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && value.OperationsReportId == reportId && value.OwnerId == ownerId);

    private static string? NormalizeUid(string? uid)
    {
        if (uid is null)
        {
            return null;
        }
        if (!long.TryParse(uid.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string ActiveKey(string ownerId, string reportId, string? uid) =>
        AiJobPurposes.AUDIENCE_PREFERENCES + ":" + ownerId + ":" + reportId + ":" + (uid ?? "group");

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
