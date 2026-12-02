using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

/// <summary>在主站按当前账号权限读取冻结来源，或执行已获确认的业务请求。</summary>
public sealed class AgentDataTools
{
    private const int PAGE_SIZE = AgentRecordingReads.PAGE_SIZE;
    private readonly IMongoContext context;
    private readonly AgentRecordingReads recordings;
    private readonly AgentArchiveStore archives;
    private readonly AgentAudienceDirectory audience;
    private readonly AgentReportReads reportReads;
    private readonly AgentReportMentions reportMentions;
    private readonly AgentMedalReads medalReads;
    private readonly AiAnalysisService analysis;
    private readonly MediaJobService media;
    private readonly AgentIdentityIndex identities;

    internal AgentDataTools(IMongoContext context, AgentArchiveStore archives, AgentAudienceDirectory audience,
        OperationsAnalyticsReportService reports, OperationsAnalyticsHistoryService history, AiAnalysisService analysis,
        MediaJobService media, AgentIdentityIndex identities, OperationsAnalyticsRankingService rankings, OperationsAudienceArchiveReader reportArchives,
        ISettingsStore settingsStore, AudienceMedalHistoryService medalHistory, OperationsMedalAnalyticsService medalAnalytics)
    {
        this.context = context;
        this.archives = archives;
        this.audience = audience;
        reportReads = new(context, reports, history, rankings, reportArchives, settingsStore, medalAnalytics);
        medalReads = new(medalHistory);
        reportMentions = new(context, reports);
        this.analysis = analysis;
        this.media = media;
        this.identities = identities;
        recordings = new(context, archives);
    }

    /// <summary>提供主站原生工具的完整定义。</summary>
    public static JsonArray Describe() => AgentToolDefinitions.Describe();

    /// <summary>判断工具是否需要用户确认业务写入。</summary>
    public static bool IsWrite(string name) => AgentToolDefinitions.IsWrite(name);

    /// <summary>返回访问该工具及其返回内容所需权限。</summary>
    public static IReadOnlyList<string> PermissionsFor(string name) =>
        AgentToolDefinitions.Tools.TryGetValue(name, out var tool)
            ? [PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS, ..tool.Permissions] : throw AgentToolArguments.Invalid();

    /// <summary>按实时账号状态校验会话及额外的数据权限。</summary>
    public async Task RequireAsync(string ownerId, IEnumerable<string> permissions, CancellationToken ct) =>
        _ = await UserAsync(ownerId, permissions, ct);

    /// <summary>重新检查已保存结果引用的录播当前是否可见。</summary>
    public async Task RecheckSourcesAsync(string ownerId, IEnumerable<string> permissions, IEnumerable<string> sessionIds, CancellationToken ct)
    {
        await RequireAsync(ownerId, permissions, ct);
        if (!await AgentArchiveStore.AreSourcesVisibleAsync(context, sessionIds, ct))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
    }

    internal async Task<HashSet<string>> VisibleConversationsAsync(string owner, IReadOnlyList<AgentConversation> page, CancellationToken ct)
    {
        var account = await UserAsync(owner, [PermissionIds.AGENT_USE], ct);
        var allowed = page.Where(c => account.Role == "Admin" || c.RequiredPermissions.All(account.Permissions.Contains)).ToArray();
        var sessions = context.Collection<BroadcastSession>("sessions");
        var visible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ids in allowed.SelectMany(c => c.SourceSessionIds).Distinct(StringComparer.Ordinal).Chunk(128))
        {
            visible.UnionWith(await sessions.Find(s => ids.Contains(s.Id) && !s.IsHidden && !s.IsTrashed && s.ProjectionReady)
                .Project(s => s.Id).ToListAsync(ct));
        }
        return allowed.Where(c => c.SourceSessionIds.All(visible.Contains)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
    }

    internal async Task ReleaseSnapshotsAsync(string ownerId, string removingConversation, IEnumerable<DateTime> times, CancellationToken ct)
    {
        var turns = context.Collection<AgentTurn>("agent_turns");
        var snapshots = context.Collection<AgentSourceSnapshot>("agent_source_snapshots");
        foreach (var batch in times.Distinct().Chunk(128))
        {
            var shared = await turns.Find(turn => turn.OwnerId == ownerId && turn.Kind == "chat" &&
                turn.ConversationId != removingConversation && batch.Contains(turn.CreatedAtUtc)).Project(turn => turn.CreatedAtUtc).ToListAsync(ct);
            var unused = batch.Except(shared).ToArray();
            if (unused.Length > 0)
            {
                await snapshots.DeleteManyAsync(snapshot => snapshot.OwnerId == ownerId && unused.Contains(snapshot.AsOfUtc), ct);
            }
        }
    }

    /// <summary>按提及类型和当前账号权限搜索录像、观众、主播及自己的运营报表。</summary>
    public async Task<JsonNode> MentionsAsync(string ownerId, string? query, CancellationToken ct, string? kind = null)
    {
        var term = query?.Trim() ?? "";
        if (term.Length > 2048 || kind is not (null or "session" or "room" or "user" or "report"))
        {
            throw AgentToolArguments.Invalid();
        }
        var user = await UserAsync(ownerId, [PermissionIds.VIEW_RECORDINGS], ct);
        var canReadOperations = user.Role == "Admin" || user.Permissions.Contains(PermissionIds.VIEW_OPERATIONS_ANALYTICS);
        if (kind is ("user" or "report") && !canReadOperations)
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        string[] kinds = kind is not null ? [kind] : canReadOperations ? ["session", "user", "room", "report"] : ["session", "room"];
        var pages = await Task.WhenAll(kinds.Select(category => category switch
        {
            "session" => recordings.FindMentionsAsync(term, ct),
            "report" => reportMentions.SearchAsync(ownerId, term, ct),
            _ => identities.SearchAsync(term, category, ct)
        }));
        var items = pages.SelectMany(page => page.Select((candidate, position) => new { candidate, position }))
            .OrderByDescending(row => row.candidate.Id.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(row => row.candidate.Name.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenBy(row => row.position).Take(PAGE_SIZE).Select(row => row.candidate);
        await RequireAsync(ownerId, kinds.Any(category => category is "user" or "report") ? [PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS]
            : [PermissionIds.VIEW_RECORDINGS], ct);
        return AgentRecordingReads.Json(new { items });
    }

    internal async Task<AgentMentionedText> BindAsync(string ownerId, string text, OperationsQuestionMention[] mentions, CancellationToken ct)
    {
        var bindings = mentions.Select(item => new AgentMentionCandidate(item.Kind, item.Id, text.Substring(item.Start + 1, item.Length - 1))).ToArray();
        string[] permissions = !bindings.Any(item => item.Kind is "user" or "report") ? [PermissionIds.VIEW_RECORDINGS]
            : [PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS];
        await RequireAsync(ownerId, permissions, ct);
        var people = bindings.Where(item => item.Kind is "user" or "room").ToArray();
        var selected = bindings.Where(item => item.Kind == "session").ToArray();
        var (origins, streamerUids) = await identities.BindAsync(people, ct);
        var sessions = selected.Length == 0 ? [] : await recordings.BindMentionsAsync(selected, ct);
        var reportSources = await reportMentions.BindAsync(ownerId, bindings.Where(item => item.Kind == "report"), ct);
        if (reportSources.Length > 0)
        {
            await RecheckSourcesAsync(ownerId, permissions, reportSources, ct);
        }
        var verified = mentions.Select(item => item with
        {
            StreamerUid = item.Kind == "room" ? streamerUids.GetValueOrDefault(item.Id) : null
        }).ToArray();
        return new(System.Text.Json.JsonSerializer.Serialize(new { text, mentions = bindings }, JsonFiles.Options), permissions,
            origins.Concat(sessions).Concat(reportSources).Distinct(StringComparer.Ordinal).ToArray(), verified);
    }

    /// <summary>按工具参数与回合冻结时间读取内容。</summary>
    public async Task<JsonNode> ReadAsync(string ownerId, string name, JsonObject arguments, DateTime asOfUtc, CancellationToken ct, string? turnId = null)
    {
        await RequireAsync(ownerId, PermissionsFor(name), ct);
        var args = new AgentToolArguments(name, arguments);
        args.Validate();
        if (args.Text("sessionId") is { } sessionId)
        {
            await archives.VisibleAsync(sessionId, ct);
        }
        JsonNode result;
        switch (name)
        {
            case "list_sessions":
                result = await recordings.ListAsync(args, asOfUtc, ct);
                break;
            case "read_events":
                result = await recordings.EventsAsync(ownerId, args, asOfUtc, ct, turnId);
                break;
            case "read_evidence":
                result = await recordings.EvidenceAsync(ownerId, args.Required("evidenceId"), ct);
                break;
            case "create_playback_link":
                if (arguments.ContainsKey("evidenceId") && arguments.Count != 1)
                {
                    throw AgentToolArguments.Invalid();
                }
                result = await recordings.PlaybackLinkAsync(ownerId, args, asOfUtc, ct);
                break;
            case "read_statistics":
            case "get_session_metrics":
                result = await recordings.StatsAsync(ownerId, args, asOfUtc, ct, turnId);
                break;
            case "search_audience":
                var sessions = await recordings.SessionsAsync(args, asOfUtc, ct);
                var (users, sessionIds) = await audience.FindAsync(sessions, ownerId, args, asOfUtc, ct, turnId);
                var offset = (args.Page() - 1) * PAGE_SIZE;
                var items = users.Skip(offset).Take(PAGE_SIZE).Select(user => new { user.Kind, user.Id, user.Name, uid = user.Id });
                result = AgentRecordingReads.Json(new { items, total = users.Count,
                    nextPage = offset + PAGE_SIZE < users.Count ? args.Page() + 1 : (int?)null, asOfUtc, sourceSessionIds = sessionIds });
                break;
            case "list_reports":
                result = await reportReads.ListAsync(ownerId, args, asOfUtc, ct);
                break;
            case "read_fan_medal_history":
                result = await medalReads.ReadAsync(args, asOfUtc, ct);
                break;
            case "read_report_status":
            case "read_report":
                result = await reportReads.ReadAsync(ownerId, args, asOfUtc, turnId, name == "read_report_status", ct);
                break;
            case "read_session_analytics":
                result = await recordings.AnalyticsAsync(ownerId, args, asOfUtc, ct, turnId);
                break;
            case "list_clips":
                result = await ClipsAsync(ownerId, args, asOfUtc, ct);
                break;
            default:
                throw AgentToolArguments.Invalid();
        }
        var sources = result["sourceSessionIds"]?.AsArray().Select(node => node!.GetValue<string>()) ?? [];
        await RecheckSourcesAsync(ownerId, PermissionsFor(name), sources, ct);
        return result;
    }

    /// <summary>将已确认内容按稳定 actionId 投递到原有业务队列。</summary>
    public async Task<JsonNode> ExecuteApprovedAsync(string ownerId, string actionId, string name, JsonObject arguments, CancellationToken ct, DateTime? asOfUtc = null)
    {
        var actor = await UserAsync(ownerId, PermissionsFor(name), ct);
        var args = new AgentToolArguments(name, arguments);
        args.Validate();
        if (!IsWrite(name) || string.IsNullOrWhiteSpace(actionId))
        {
            throw AgentToolArguments.Invalid();
        }
        var id = AgentArchiveStore.Key(ownerId + ":" + name + ":" + actionId)[..32];
        if (args.Text("sessionId") is { } sessionId)
        {
            await archives.VisibleAsync(sessionId, ct);
        }
        switch (name)
        {
            case "create_clip":
                var start = args.Offset("startMs");
                var end = args.Offset("endMs");
                if (end <= start)
                {
                    throw AgentToolArguments.Invalid();
                }
                var clip = await media.CreateAsync(new()
                {
                    SessionId = args.Required("sessionId"), Kind = "Clip", Mode = "Exact", StartMs = start, EndMs = end, Title = args.Text("title") ?? ""
                }, ownerId, actor.Role == "Admin", ct, TaskProvenance.User(ownerId, actor.DisplayName), id);
                return AgentRecordingReads.Json(new { jobId = clip.Id, clip.State, clip.SessionId, sourceSessionIds = new[] { clip.SessionId } });
            case "create_report":
                var receipt = await reportReads.CreateOrReuseAsync(ownerId, actor.DisplayName, id, args, asOfUtc ?? DateTime.UtcNow, ct);
                await RecheckSourcesAsync(ownerId, PermissionsFor(name), receipt["sourceSessionIds"]!.AsArray().Select(s => s!.ToString()), ct);
                return receipt;
            case "create_highlights":
                var job = await analysis.CreateAsync(args.Required("sessionId"), ownerId, actor.DisplayName, AiJobPurposes.LIVE_MARKERS, true, ct, requestedJobId: id);
                return AgentRecordingReads.Json(new { jobId = job.Id, job.SessionId, job.State, sourceSessionIds = new[] { job.SessionId } });
            default:
                throw AgentToolArguments.Invalid();
        }
    }

    private async Task<UserAccount> UserAsync(string ownerId, IEnumerable<string> permissions, CancellationToken ct)
    {
        var user = await ActiveUserAsync(ownerId, ct);
        if (!CanUseAgent(user, permissions))
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        return user;
    }

    internal async Task<bool> CanUseAgentAsync(string userId, IEnumerable<string> permissions, CancellationToken ct) =>
        CanUseAgent(await ActiveUserAsync(userId, ct), permissions);

    private async Task<UserAccount> ActiveUserAsync(string userId, CancellationToken ct) =>
        await context.Collection<UserAccount>("users").Find(user => user.Id == userId && user.Status == "Active").FirstOrDefaultAsync(ct)
        ?? throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);

    private static bool CanUseAgent(UserAccount user, IEnumerable<string> permissions) =>
        user.Role == "Admin" || user.Permissions.Contains(PermissionIds.AGENT_USE) && permissions.All(user.Permissions.Contains);

    private async Task<JsonNode> ClipsAsync(string ownerId, AgentToolArguments args, DateTime asOfUtc, CancellationToken ct)
    {
        var sessionId = args.Text("sessionId");
        var now = DateTime.UtcNow;
        var filter = Builders<Clip>.Filter.Where(clip => clip.OwnerId == ownerId && clip.CreatedAtUtc <= asOfUtc &&
            !clip.IsTrashed && clip.ExpiresAtUtc > now) & Builders<Clip>.Filter.Ne(clip => clip.PublicationPending, true);
        if (sessionId is not null)
        {
            filter &= Builders<Clip>.Filter.Eq(clip => clip.SessionId, sessionId);
        }
        var clips = await context.Collection<Clip>("clips").Find(filter).SortByDescending(clip => clip.CreatedAtUtc).ThenBy(clip => clip.Id)
            .Skip((args.Page() - 1) * PAGE_SIZE).Limit(PAGE_SIZE + 1).Project(clip => new
            { clip.Id, clip.Title, clip.SessionId, clip.StartMs, clip.EndMs, clip.CreatedAtUtc }).ToListAsync(ct);
        var items = clips.Take(PAGE_SIZE).ToArray();
        return AgentRecordingReads.Json(new { items, nextPage = clips.Count > PAGE_SIZE ? args.Page() + 1 : (int?)null,
            sourceSessionIds = items.Select(clip => clip.SessionId) });
    }
}
