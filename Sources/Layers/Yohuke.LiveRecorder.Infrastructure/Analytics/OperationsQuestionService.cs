using System.Globalization;
using System.Text.RegularExpressions;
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

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>在发起账号及冻结报表范围内创建、读取和继续问答。</summary>
public sealed class OperationsQuestionService
{
    private const int HISTORY_PAGE_SIZE = 30;
    private const int CONTEXT_EXCHANGES = 6;
    private static FilterDefinitionBuilder<AiAnalysisJob> Filters => Builders<AiAnalysisJob>.Filter;
    private readonly IMongoContext context;
    private readonly IAppPaths paths;
    private readonly ISettingsStore settingsStore;
    private readonly OperationsAnalyticsReportService reports;
    private readonly OperationsAudienceArchiveReader archives;
    private readonly OperationsQuestionStatistics statistics;
    private readonly TimeProvider timeProvider;

    internal OperationsQuestionService(IMongoContext context, IAppPaths paths, ISettingsStore settingsStore,
        OperationsAnalyticsReportService reports, OperationsAudienceArchiveReader archives, OperationsAnalyticsRankingService rankings,
        TimeProvider timeProvider)
    {
        this.context = context;
        this.paths = paths;
        this.settingsStore = settingsStore;
        this.reports = reports;
        this.archives = archives;
        statistics = new(reports, rankings);
        this.timeProvider = timeProvider;
    }

    private IMongoCollection<AiAnalysisJob> Jobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");

    /// <summary>按时间读取当前账号在报表上的问答。</summary>
    public async Task<OperationsAiQuestionHistory> ListAsync(string reportId, string ownerId, string? before,
        bool allowStaleSnapshot, CancellationToken cancellationToken)
    {
        var report = await ReadReportAsync(reportId, ownerId, allowStaleSnapshot, cancellationToken);
        var filter = Owned(reportId, ownerId);
        if (before is not null)
        {
            var anchor = await RequireTurnAsync(reportId, ownerId, before, cancellationToken);
            filter &= Filters.Lt(value => value.CreatedAtUtc, anchor.CreatedAtUtc) |
                (Filters.Eq(value => value.CreatedAtUtc, anchor.CreatedAtUtc) & Filters.Lt(value => value.Id, anchor.Id));
        }
        var jobs = await Jobs.Find(filter).SortByDescending(value => value.CreatedAtUtc).ThenByDescending(value => value.Id)
            .Limit(HISTORY_PAGE_SIZE + 1).ToListAsync(cancellationToken);
        var page = jobs.Take(HISTORY_PAGE_SIZE).ToArray();
        var configuration = (await settingsStore.GetAsync(cancellationToken)).Ai;
        var available = await IsWorkerAvailableAsync(cancellationToken);
        return new(configuration.Enabled, available, page.Reverse().Select(job => View(job, report)).ToArray(),
            QuestionRoomAliases(report),
            jobs.Count > HISTORY_PAGE_SIZE ? page[^1].Id : null);
    }

    /// <summary>读取特定轮次及已保存的正文前缀。</summary>
    public async Task<OperationsAiQuestionTurn> ReadAsync(string reportId, string ownerId, string turnId, bool allowStaleSnapshot,
        CancellationToken cancellationToken)
    {
        var report = await ReadReportAsync(reportId, ownerId, allowStaleSnapshot, cancellationToken);
        return View(await RequireTurnAsync(reportId, ownerId, turnId, cancellationToken), report);
    }

    /// <summary>读取已校验订阅范围内的最新状态。</summary>
    public async Task<OperationsAiQuestionTurn?> ReadLiveAsync(string reportId, string ownerId, string turnId, long revision,
        IReadOnlyList<OperationsAiRoomAlias> roomAliases, CancellationToken cancellationToken)
    {
        var filter = Owned(reportId, ownerId) & Filters.Eq(value => value.Id, turnId) &
            Filters.Ne(value => value.ExecutionRevision, revision);
        var job = await Jobs.Find(filter).FirstOrDefaultAsync(cancellationToken);
        return job is null ? null : View(job, roomAliases);
    }

    /// <summary>为冻结报表创建一轮问答，重复提交返回原轮次。</summary>
    public async Task<OperationsAiQuestionTurn> CreateAsync(string reportId, string ownerId, string ownerName, string language,
        string clientTurnId, string question, CancellationToken cancellationToken)
    {
        var text = RequireText(question);
        RequireClientId(clientTurnId);
        await using var scopeLock = await reports.LockAsync(reportId, cancellationToken);
        var (reportJob, report) = await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken);
        var owned = Owned(reportId, ownerId);
        var before = await Jobs.Find(owned & Filters.Eq(value => value.OperationsClientTurnId, clientTurnId))
            .FirstOrDefaultAsync(cancellationToken);
        if (before is not null)
        {
            if (before.OperationsOriginalQuestion != text)
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
            return View(before, report);
        }
        var activeKey = ActiveKey(ownerId, reportId);
        if (await Jobs.Find(owned & Filters.Eq(value => value.ActiveKey, activeKey)).AnyAsync(cancellationToken))
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        var settings = await ReadEnabledSettingsAsync(cancellationToken);
        RequireBudget(settings, 0);
        await Task.WhenAll(AiAnalysisService.EnsureIndexesAsync(Jobs, cancellationToken),
            new AiAudienceToolReceiptStore(context).EnsureIndexesAsync(cancellationToken));
        var locale = Locale(language);
        var uid = report.Query.Uid;
        var reportInput = await reports.ReadInputAsync(reportJob, cancellationToken);
        var roomTokens = report.Query.RoomIds.Select((id, index) => (Id: id, Token: RoomToken(index + 1)))
            .ToDictionary(item => item.Id, item => item.Token, StringComparer.Ordinal);
        var sources = await archives.DescribeAsync(reportInput, roomTokens, cancellationToken);
        var user = uid is null ? null : (await reports.ReadUserAsync(reportJob, uid, cancellationToken))?.Detail ?? new() { Uid = uid };
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, user, [], roomTokens, locale);
        var history = await Jobs.Find(owned & Filters.Eq(value => value.State, "Completed"))
            .SortByDescending(value => value.CreatedAtUtc).ThenByDescending(value => value.Id).Limit(CONTEXT_EXCHANGES)
            .Project(value => new { value.OperationsQuestion, value.Result.OperationsAnswer }).ToListAsync(cancellationToken);
        var preferences = await Jobs.Find(value => value.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && value.OwnerId == ownerId &&
                value.OperationsReportId == reportId && value.AudienceParentId == null && value.AudienceUid == uid && value.State == "Completed" &&
                value.Snapshot.SourceFingerprint == report.Fingerprint && value.AudienceReportArtifactSha256 == reportJob.IndexSha256)
            .SortByDescending(value => value.CreatedAtUtc).ThenByDescending(value => value.Id)
            .Project(value => new { value.AudienceInput, value.Result.AudiencePreferences }).FirstOrDefaultAsync(cancellationToken);
        var preferenceSummary = preferences?.AudiencePreferences?.Overview;
        if (preferenceSummary is not null && preferences?.AudienceInput is { } priorInput)
        {
            preferenceSummary = ReplaceAliases(preferenceSummary, report, priorInput.Language);
        }
        await reports.RequireVersionAsync(reportId, ownerId, report.Fingerprint, cancellationToken, reportJob.IndexSha256, uid);
        var title = locale switch
        {
            "en-US" => "Report Q&A",
            "ja-JP" => "レポートへの質問",
            _ => "报表问答"
        };

        var job = new AiAnalysisJob
        {
            Purpose = AiJobPurposes.OPERATIONS_QUESTION,
            OwnerId = ownerId, OwnerName = ownerName, OperationsReportId = reportId, AudienceUid = uid,
            AudienceReportArtifactSha256 = reportJob.IndexSha256, InspectionEnabled = true,
            OperationsClientTurnId = clientTurnId, OperationsOriginalQuestion = text, ActiveKey = activeKey,
            CreatedAtUtc = timeProvider.GetUtcNow().UtcDateTime, Provenance = TaskProvenance.User(ownerId, ownerName),
            Settings = AiSettingsSecrets.Redact(settings), CredentialFingerprint = AiSettingsSecrets.Fingerprint(settings),
            TokenBudget = settings.MinimumTokens,
            Identity = AiArchiveDataSource.Identity(report.Fingerprint, settings, AiJobPurposes.OPERATIONS_QUESTION),
            Input = new() { Fingerprint = report.Fingerprint, Title = title },
            Snapshot = new() { Title = title, SourceFingerprint = report.Fingerprint, EvidenceCount = evidence.Count },
            AudienceInput = new()
            {
                Scope = uid is null ? "Group" : "User", Language = locale, Evidence = evidence, ArchiveSources = sources,
                UsesOriginalDanmu = true, InspectionEnabled = true
            },
            OperationsQuestion = new()
            {
                Question = ReplaceRoomNames(text, reportJob.ReportRooms), Language = locale, PreferenceSummary = preferenceSummary,
                History = history.AsEnumerable().Reverse().Where(value => value.OperationsQuestion is not null && value.OperationsAnswer is not null)
                    .Select(value => RecentExchange(value.OperationsQuestion!, value.OperationsAnswer!, reportJob.ReportRooms)).ToArray()
            }
        };
        job.Settings.HasApiKey = false;
        job.Result = new()
        {
            JobId = job.Id, Purpose = job.Purpose, SourceFingerprint = report.Fingerprint, Model = job.Settings.Model
        };
        try
        {
            await Jobs.InsertOneAsync(job, cancellationToken: cancellationToken);
        }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        return View(job, report);
    }

    /// <summary>提交对当前澄清的回答并继续原轮次。</summary>
    public async Task<OperationsAiQuestionTurn> ReplyAsync(string reportId, string ownerId, string turnId, string clientReplyId,
        string clarificationId, string reply, CancellationToken cancellationToken)
    {
        var text = RequireText(reply);
        RequireClientId(clientReplyId);
        var report = await ReadReportAsync(reportId, ownerId, allowStaleSnapshot: false, cancellationToken);
        await using var guard = await AiJobExecutionService.LockJobAsync(paths, turnId, cancellationToken);
        var job = await RequireTurnAsync(reportId, ownerId, turnId, cancellationToken);
        var input = job.OperationsQuestion!;
        if (input.Replies.FirstOrDefault(item => item.ClientReplyId == clientReplyId) is { } existing)
        {
            if (existing.Reply != text || existing.ClarificationId != clarificationId)
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
            return View(job, report);
        }
        if (job.State != "AwaitingReply" || job.Result.OperationsAnswer?.Clarification is not { } clarification ||
            clarification.Id != clarificationId)
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        var configuration = await ReadEnabledSettingsAsync(cancellationToken);
        if (AiSettingsSecrets.Fingerprint(configuration) != job.CredentialFingerprint ||
            AiConnectionTestCoordinator.ConfigurationFingerprint(configuration) != AiConnectionTestCoordinator.ConfigurationFingerprint(job.Settings))
        {
            throw AiErrors.CreateException("AI_CONFIGURATION_CHANGED", 409);
        }
        RequireBudget(job.Settings, job.ModelRequests);
        job.OperationsQuestion = input with
        {
            Replies = [.. input.Replies, new(clientReplyId, clarificationId, clarification.Question, text)]
        };
        var updated = await Jobs.UpdateOneAsync(Owned(reportId, ownerId) & AiJobStateUpdates.Current(job),
            AiJobStateUpdates.Advance(Builders<AiAnalysisJob>.Update.Set(value => value.OperationsQuestion, job.OperationsQuestion)
                .Set(value => value.State, "Queued").Set(value => value.LastProgressAtUtc, timeProvider.GetUtcNow().UtcDateTime)),
            cancellationToken: cancellationToken);
        if (updated.MatchedCount != 1)
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        job.State = "Queued";
        job.ExecutionRevision++;
        return View(job, report);
    }

    /// <summary>取消账号自己的问答，包括正在等待澄清的轮次。</summary>
    public async Task CancelAsync(string reportId, string ownerId, string turnId, CancellationToken cancellationToken)
    {
        await using var guard = await AiJobExecutionService.LockJobAsync(paths, turnId, cancellationToken);
        var job = await RequireTurnAsync(reportId, ownerId, turnId, cancellationToken);
        var filter = Owned(reportId, ownerId) & Filters.Eq(value => value.Id, turnId);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (job.State == "AwaitingReply")
        {
            await Jobs.UpdateOneAsync(filter & AiJobStateUpdates.Current(job),
                AiJobStateUpdates.Advance(Builders<AiAnalysisJob>.Update.Set(value => value.State, "Cancelled")
                    .Set(value => value.ActiveKey, null).Set(value => value.CancelRequested, true)
                    .Set(value => value.ErrorCode, "AI_CANCELLED").Set(value => value.FinishedAtUtc, now)),
                cancellationToken: cancellationToken);
            return;
        }
        await AiJobStateUpdates.RequestCancellationAsync(Jobs, filter, now, cancellationToken);
    }

    internal async Task RequireExecutionAsync(AiAnalysisJob job, CancellationToken cancellationToken, bool verifyArchiveScope = true)
    {
        var user = await context.Collection<UserAccount>("users").Find(account => account.Id == job.OwnerId && account.Status == "Active")
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null || user.Role != "Admin" && (!user.Permissions.Contains(PermissionIds.VIEW_RECORDINGS) ||
            !user.Permissions.Contains(PermissionIds.VIEW_OPERATIONS_ANALYTICS) || !user.Permissions.Contains(PermissionIds.GENERATE_ANALYTICS)) ||
            job.OperationsReportId is not { Length: > 0 } reportId || job.OperationsQuestion is null)
        {
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        await reports.RequireVersionAsync(reportId, job.OwnerId, job.Snapshot.SourceFingerprint, cancellationToken,
            job.AudienceReportArtifactSha256, job.AudienceUid, verifyArchiveScope);
    }

    internal Task<OperationsQuestionToolPage> ReadStatisticsAsync(AiAnalysisJob job, OperationsQuestionAnalyticsQuery query,
        string evidenceId, CancellationToken cancellationToken) => statistics.ReadAsync(job, query, evidenceId, cancellationToken);

    internal async Task<OperationsQuestionInput> WorkerInputAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        var input = job.OperationsQuestion!;
        if (input.Replies.Count == 0)
        {
            return input;
        }
        var report = await reports.RequireOwnedAsync(job.OperationsReportId!, job.OwnerId, cancellationToken);
        return input with { Replies = input.Replies.Select(item => item with { Reply = ReplaceRoomNames(item.Reply, report.ReportRooms) }).ToArray() };
    }

    internal Task<bool> HasLaterTurnAsync(AiAnalysisJob job, CancellationToken cancellationToken) => Jobs.Find(
        Owned(job.OperationsReportId!, job.OwnerId) & (Filters.Gt(value => value.CreatedAtUtc, job.CreatedAtUtc) |
            (Filters.Eq(value => value.CreatedAtUtc, job.CreatedAtUtc) & Filters.Gt(value => value.Id, job.Id))))
        .AnyAsync(cancellationToken);

    internal static string ActiveKey(AiAnalysisJob job) => ActiveKey(job.OwnerId, job.OperationsReportId!);

    internal static string RoomToken(int position) => "[[room:" + position.ToString(CultureInfo.InvariantCulture) + "]]";

    private static IReadOnlyList<OperationsAiRoomAlias> QuestionRoomAliases(OperationsAnalyticsReport report) =>
        report.Query.RoomIds.Select((id, index) => new OperationsAiRoomAlias(RoomToken(index + 1), id)).ToArray();

    private async Task<OperationsAnalyticsReport> ReadReportAsync(string reportId, string ownerId, bool allowStaleSnapshot,
        CancellationToken cancellationToken)
    {
        var idle = Owned(reportId, ownerId) & Filters.In(value => value.State, new[] { "Queued", "AwaitingReply" });
        (OperationsAnalyticsJob Job, OperationsAnalyticsReport Report) published;
        try
        {
            published = await reports.RequirePublishedAsync(reportId, ownerId, cancellationToken, allowStaleSnapshot);
        }
        catch (InfrastructureException error) when (error.Code is nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_STALE) or
            nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE))
        {
            await InterruptIdleTurnsAsync(idle, cancellationToken);
            throw;
        }
        if (allowStaleSnapshot && await Jobs.Find(idle).AnyAsync(cancellationToken))
        {
            try
            {
                await reports.RequireCurrentScopeAsync(published.Job, cancellationToken);
            }
            catch (InfrastructureException error) when (error.Code == nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_STALE))
            {
                await InterruptIdleTurnsAsync(idle, cancellationToken);
            }
        }
        return published.Report;
    }

    private Task InterruptIdleTurnsAsync(FilterDefinition<AiAnalysisJob> idle, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return Jobs.UpdateManyAsync(idle, AiJobStateUpdates.Advance(Builders<AiAnalysisJob>.Update.Set(value => value.State, "Interrupted")
            .Set(value => value.ActiveKey, null).Set(value => value.ErrorCode, nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_STALE))
            .Set(value => value.LeaseOwner, null).Set(value => value.LeaseUntilUtc, null)
            .Set(value => value.FinishedAtUtc, now).Set(value => value.LastProgressAtUtc, now)), cancellationToken: cancellationToken);
    }

    private static string ActiveKey(string ownerId, string reportId) => AiJobPurposes.OPERATIONS_QUESTION + ":" + ownerId + ":" + reportId;

    private async Task<AiAnalysisJob> RequireTurnAsync(string reportId, string ownerId, string turnId, CancellationToken cancellationToken) =>
        await Jobs.Find(Owned(reportId, ownerId) & Filters.Eq(value => value.Id, turnId))
            .FirstOrDefaultAsync(cancellationToken) ?? throw AiErrors.CreateException("AI_JOB_NOT_FOUND", 404);

    private static FilterDefinition<AiAnalysisJob> Owned(string reportId, string ownerId) => Filters.Where(value =>
        value.Purpose == AiJobPurposes.OPERATIONS_QUESTION && value.OperationsReportId == reportId && value.OwnerId == ownerId);

    private static OperationsAiQuestionTurn View(AiAnalysisJob job, OperationsAnalyticsReport report) =>
        View(job, QuestionRoomAliases(report));

    private static OperationsAiQuestionTurn View(AiAnalysisJob job, IReadOnlyList<OperationsAiRoomAlias> aliases) => new()
    {
        Id = job.Id, Revision = job.ExecutionRevision, Question = job.OperationsOriginalQuestion ?? job.OperationsQuestion!.Question,
        Replies = job.OperationsQuestion!.Replies, State = job.State, Draft = job.OperationsQuestionDraft,
        Answer = job.State == "Completed" ? job.Result.OperationsAnswer : null,
        Clarification = job.State == "AwaitingReply" ? job.Result.OperationsAnswer?.Clarification : null,
        Evidence = job.State == "Completed" ? job.AudienceResultEvidence : [], Activities = job.OperationsQuestionActivities,
        RoomAliases = aliases, CreatedAtUtc = job.CreatedAtUtc, FinishedAtUtc = job.FinishedAtUtc,
        ErrorCode = job.ErrorCode, CancelRequested = job.CancelRequested
    };

    private async Task<AiSettings> ReadEnabledSettingsAsync(CancellationToken cancellationToken)
    {
        var configuration = (await settingsStore.GetAsync(cancellationToken)).Ai;
        AiAnalysisPolicy.Validate(configuration);
        if (!configuration.Enabled)
        {
            throw AiErrors.CreateException("AI_DISABLED", 409);
        }
        return configuration;
    }

    private Task<bool> IsWorkerAvailableAsync(CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-30);
        return context.Collection<TranscodeWorker>("transcodeWorkers").Find(worker => worker.Kind == "AI" && worker.Enabled &&
            worker.Capabilities.AiExecutionVersion >= OperationsQuestionInput.EXECUTION_VERSION && worker.LastSeenAtUtc >= cutoff &&
            worker.ConfigurationError == null && worker.ConfigurationRevision == worker.AppliedConfigurationRevision &&
            worker.Configuration.TempDirectory != "").AnyAsync(cancellationToken);
    }

    private static void RequireBudget(AiSettings settings, int used)
    {
        if (settings.MaxModelRequests > 0 && settings.MaxModelRequests - used < 2)
        {
            throw AiErrors.CreateException("AI_CALL_LIMIT_REACHED", 409);
        }
    }

    private static string RequireText(string? value) => value?.Trim() is { Length: > 0 and <= OperationsQuestionInput.MAX_QUESTION_LENGTH } text
        ? text : throw new InfrastructureException(MessageCode.REQUEST_INVALID);

    private static void RequireClientId(string? value)
    {
        if (value is not { Length: > 0 and <= 80 } || !value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
    }

    private static string Locale(string language) => language is "en-US" or "ja-JP" ? language : "zh-CN";

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value :
        value[..(char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength)];

    private static OperationsQuestionExchange RecentExchange(OperationsQuestionInput input, OperationsQuestionAnswer answer,
        IReadOnlyList<OperationsAnalyticsRoom> rooms)
    {
        var context = Truncate(input.Question, 600);
        foreach (var reply in input.Replies.TakeLast(3))
        {
            context += "\n" + Truncate(reply.Question, 150) + "\n" + Truncate(ReplaceRoomNames(reply.Reply, rooms), 150);
        }
        return new(context, Truncate(answer.Text, 1200));
    }

    private static string ReplaceRoomNames(string text, IReadOnlyList<OperationsAnalyticsRoom> rooms) => ReplaceRoomReferences(text,
        rooms.Select((room, index) => (Label: room.Name.Trim(), Position: index + 1))
            .Where(item => item.Label.Length > 1 && !item.Label.All(char.IsAsciiDigit)), protectWords: true);

    private static string ReplaceAliases(string text, OperationsAnalyticsReport report, string language) => ReplaceRoomReferences(text,
        OperationsAnalyticsAiEvidenceMetrics.DisplayRoomAliases(report, language).Select((item, index) => (item.Alias, index + 1)),
        protectWords: false);

    private static string ReplaceRoomReferences(string text, IEnumerable<(string Label, int Position)> references, bool protectWords)
    {
        var labels = references.GroupBy(item => item.Label, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => RoomToken(group.Single().Position), StringComparer.OrdinalIgnoreCase);
        if (labels.Count == 0)
        {
            return text;
        }
        var terms = labels.Keys.OrderByDescending(value => value.Length).Select(value => Regex.Escape(value));
        var pattern = (protectWords ? "(?<![A-Za-z0-9_])" : "") + "(?:" + string.Join('|', terms) + ")" +
            (protectWords ? "(?![A-Za-z0-9_])" : "(?![0-9])");
        return Regex.Replace(text, pattern, match => labels[match.Value], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
