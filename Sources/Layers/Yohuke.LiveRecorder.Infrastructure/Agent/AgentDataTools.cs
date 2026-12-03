using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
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
    private readonly VideoCommentArchive videoComments;
    private readonly AgentReportReads reportReads;
    private readonly AgentReportMentions reportMentions;
    private readonly AgentMedalReads medalReads;
    private readonly AgentPlatformArchiveReads platformReads;
    private readonly AiAnalysisService analysis;
    private readonly MediaJobService media;
    private readonly AgentIdentityIndex identities;

    internal AgentDataTools(IMongoContext context, AgentArchiveStore archives, AgentAudienceDirectory audience,
        OperationsAnalyticsReportService reports, OperationsAnalyticsHistoryService history, AiAnalysisService analysis,
        MediaJobService media, AgentIdentityIndex identities, OperationsAnalyticsRankingService rankings, OperationsAudienceArchiveReader reportArchives,
        ISettingsStore settingsStore, AudienceMedalHistoryService medalHistory, OperationsMedalAnalyticsService medalAnalytics,
        PlatformArchiveService platformArchives, Library.SessionArchiveService liveArchives, VideoCommentArchive videoComments)
    {
        this.context = context;
        this.archives = archives;
        this.audience = audience;
        this.videoComments = videoComments;
        reportReads = new(context, reports, history, rankings, reportArchives, settingsStore, medalAnalytics);
        medalReads = new(medalHistory);
        platformReads = new(platformArchives, liveArchives);
        reportMentions = new(context, reports);
        this.analysis = analysis;
        this.media = media;
        this.identities = identities;
        recordings = new(context, archives);
    }

    /// <summary>提供主站原生工具的完整定义。</summary>
    public static JsonArray Describe() => AgentToolDefinitions.Describe();

    internal async Task<JsonArray> AuthorizedToolsAsync(string ownerId, CancellationToken ct)
    {
        var user = await UserAsync(ownerId, [], ct);
        var authorized = new JsonArray();
        foreach (var tool in Describe())
        {
            var definition = tool!["function"]!;
            var name = definition["name"]!.GetValue<string>();
            if (!CanUseAgent(user, PermissionsFor(name)))
            {
                continue;
            }
            authorized.Add(tool.DeepClone());
        }
        return authorized;
    }

    /// <summary>判断工具是否需要用户确认业务写入。</summary>
    public static bool IsWrite(string name) => AgentToolDefinitions.IsWrite(name);

    /// <summary>返回访问该工具及其返回内容所需权限。</summary>
    public static IReadOnlyList<string> PermissionsFor(string name, JsonObject? arguments = null)
    {
        if (!AgentToolDefinitions.Tools.TryGetValue(name, out var tool))
        {
            throw AgentToolArguments.Invalid();
        }
        if (name is "read_video_comments" or "list_archive_streamers" or "read_archive_snapshots" or "read_fan_medal_history" or "search_audience")
        {
            return [PermissionIds.AGENT_USE, ..tool.Permissions];
        }
        var needsArchiveOnly = name is "list_sessions" or "read_events" or "read_evidence" or "get_session_metrics" or
            "read_session_analytics" or "read_statistics" or "create_report" ||
            name == "read_report" && arguments?["section"] is JsonValue section && section.TryGetValue<string>(out var value) &&
            value.Trim() is "sources" or "events";
        var needsArchiveAndMedia = name == "create_highlights" || name == "create_playback_link" && arguments?.ContainsKey("evidenceId") == true;
        List<string> permissions = [PermissionIds.AGENT_USE, ..tool.Permissions];
        if (needsArchiveOnly || needsArchiveAndMedia)
        {
            permissions.Add(PermissionIds.VIEW_LIVE_ARCHIVES);
        }
        if (!needsArchiveOnly)
        {
            permissions.Add(PermissionIds.VIEW_RECORDINGS);
        }
        if (name == "read_report" && arguments is not null)
        {
            if (arguments["section"] is JsonValue category && category.TryGetValue<string>(out var sectionName) &&
                sectionName.Trim() is "guards" or "medals")
            {
                permissions.Add(PermissionIds.VIEW_LIVE_ARCHIVES);
            }
            if (arguments["includePlatformSnapshots"] is JsonValue include && include.TryGetValue<bool>(out var requested) && requested)
            {
                permissions.Add(PermissionIds.VIEW_LIVE_ARCHIVES);
            }
        }
        return permissions.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>按实时账号状态校验会话及额外的数据权限。</summary>
    public async Task RequireAsync(string ownerId, IEnumerable<string> permissions, CancellationToken ct) =>
        _ = await UserAsync(ownerId, permissions, ct);

    internal static string[] ArchiveDependencies(string[]? tracked, IEnumerable<string> permissions, IEnumerable<string> sessionIds)
    {
        return tracked ?? (permissions.Contains(PermissionIds.VIEW_LIVE_ARCHIVES) ? sessionIds.ToArray() : []);
    }

    internal static string[] ToolArchiveDependencies(string name, JsonObject arguments, string[] ids)
    {
        var needsArchive = name == "read_report" ? arguments["section"]?.GetValue<string>()?.Trim() is "events" or "sources"
            : name != "create_report" && PermissionsFor(name, arguments).Contains(PermissionIds.VIEW_LIVE_ARCHIVES);
        return needsArchive ? ids : [];
    }

    private static bool CanReadSources(string[] ids, string[]? rawArchiveIds, IEnumerable<string> permissions,
        IReadOnlyDictionary<string, (SessionArchiveState State, bool PurgedFromTrash)> visible)
    {
        if (!ids.All(visible.ContainsKey))
        {
            return false;
        }
        var rawIds = ArchiveDependencies(rawArchiveIds, permissions, ids);
        return rawIds.All(id => visible.TryGetValue(id, out var source) && source.State != SessionArchiveState.InTrash &&
            (source.State != SessionArchiveState.Purged || rawArchiveIds is null && !source.PurgedFromTrash));
    }

    /// <summary>按保存结果的来源范围校验录播与冻结档案的可见性。</summary>
    public async Task RecheckSourcesAsync(string ownerId, IEnumerable<string> permissions, IEnumerable<string> sessionIds, CancellationToken ct,
        string[]? rawArchiveIds = null)
    {
        await RequireAsync(ownerId, permissions, ct);
        var ids = sessionIds.Distinct(StringComparer.Ordinal).ToArray();
        var visible = await AgentArchiveStore.VisibleSourceStatesAsync(context, ids, ct);
        if (!CanReadSources(ids, rawArchiveIds, permissions, visible))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
    }

    internal async Task<HashSet<string>> VisibleConversationsAsync(string owner, IReadOnlyList<AgentConversation> page, CancellationToken ct)
    {
        var account = await UserAsync(owner, [PermissionIds.AGENT_USE], ct);
        var allowed = page.Where(c => account.Role == "Admin" || c.RequiredPermissions.All(account.Permissions.Contains)).ToArray();
        var visible = await AgentArchiveStore.VisibleSourceStatesAsync(context, allowed.SelectMany(c => c.SourceSessionIds), ct);
        return allowed.Where(c => CanReadSources(c.SourceSessionIds, c.RawArchiveSessionIds, c.RequiredPermissions, visible))
            .Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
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
        var user = await UserAsync(ownerId, [], ct);
        var canReadArchives = CanUseAgent(user, [PermissionIds.VIEW_LIVE_ARCHIVES]);
        var canReadRooms = canReadArchives || CanUseAgent(user, [PermissionIds.VIEW_RECORDINGS]);
        var canReadReports = canReadRooms && CanUseAgent(user, [PermissionIds.VIEW_OPERATIONS_ANALYTICS]);
        var kinds = new List<string>();
        if (canReadRooms)
        {
            kinds.Add("session");
        }
        if (canReadArchives)
        {
            kinds.Add("user");
        }
        if (canReadRooms)
        {
            kinds.Add("room");
        }
        if (canReadReports)
        {
            kinds.Add("report");
        }
        if (kinds.Count == 0 || kind is not null && !kinds.Contains(kind))
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        var categories = kind is null ? kinds.ToArray() : [kind];
        var permissions = DiscoveryPermissions(user, categories);
        var searches = categories.Select(category => category switch
        {
            "session" => recordings.FindMentionsAsync(term, ct, mediaOnly: !canReadArchives),
            "report" => reportMentions.SearchAsync(ownerId, term, ct),
            _ => identities.SearchAsync(term, category, ct)
        }).ToList();
        if (categories.Contains("user"))
        {
            searches.Add(CommentMentionsAsync(term, ct));
        }
        var pages = await Task.WhenAll(searches);
        var items = pages.SelectMany(page => page.Select((candidate, position) => new { candidate, position }))
            .OrderByDescending(row => row.candidate.Id.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(row => row.candidate.Name.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenBy(row => row.position).Select(row => row.candidate).DistinctBy(item => (item.Kind, item.Id)).Take(PAGE_SIZE);
        await RequireAsync(ownerId, permissions, ct);
        return AgentRecordingReads.Json(new { items });
    }

    private async Task<IReadOnlyList<AgentMentionCandidate>> CommentMentionsAsync(string term, CancellationToken ct)
    {
        var authors = await videoComments.SearchAuthorsAsync(null, term, null, DateTime.UtcNow, 1, ct);
        return authors.Items.Select(author => new AgentMentionCandidate("user", author.Uid, author.Name)).ToArray();
    }

    internal async Task<AgentMentionedText> BindAsync(string ownerId, string text, OperationsQuestionMention[] mentions, CancellationToken ct)
    {
        var bindings = mentions.Select(item => new AgentMentionCandidate(item.Kind, item.Id, text.Substring(item.Start + 1, item.Length - 1))).ToArray();
        var user = await UserAsync(ownerId, [], ct);
        var canReadArchives = CanUseAgent(user, [PermissionIds.VIEW_LIVE_ARCHIVES]);
        if (!canReadArchives && bindings.Any(item => item.Kind == "user"))
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        var kinds = bindings.Select(item => item.Kind).Where(kind => kind != "user").ToHashSet();
        if (kinds.Count > 0)
        {
            DiscoveryPermissions(user, kinds);
        }
        var people = bindings.Where(item => item.Kind is "room" or "user").ToArray();
        var unresolved = new HashSet<AgentMentionCandidate>();
        var (origins, streamerUids) = await identities.BindAsync(people, ct, unresolved);
        if (origins.Length > 0)
        {
            kinds.Add("user");
        }
        var permissions = kinds.Count > 0 ? DiscoveryPermissions(user, kinds).ToList() : [];
        if (unresolved.Count > 0)
        {
            var now = DateTime.UtcNow;
            foreach (var candidate in unresolved)
            {
                if (!await videoComments.HasAuthorAsync(candidate.Id, candidate.Name, now, ct))
                {
                    throw AgentToolArguments.Invalid();
                }
            }
            permissions.Add(PermissionIds.VIEW_LIVE_ARCHIVES);
        }
        var selected = bindings.Where(item => item.Kind == "session").ToArray();
        var sessions = selected.Length == 0 ? [] : await recordings.BindMentionsAsync(selected, ct,
            mediaOnly: !permissions.Contains(PermissionIds.VIEW_LIVE_ARCHIVES));
        var reportSources = await reportMentions.BindAsync(ownerId, bindings.Where(item => item.Kind == "report"), ct);
        await RecheckSourcesAsync(ownerId, permissions, reportSources, ct, []);
        var verified = mentions.Select(item => item with
        {
            StreamerUid = item.Kind == "room" ? streamerUids.GetValueOrDefault(item.Id) : null
        }).ToArray();
        return new(System.Text.Json.JsonSerializer.Serialize(new { text, mentions = bindings }, JsonFiles.Options), permissions.Distinct().ToArray(),
            origins.Concat(sessions).Concat(reportSources).Distinct(StringComparer.Ordinal).ToArray(), verified,
            origins.Concat(permissions.Contains(PermissionIds.VIEW_LIVE_ARCHIVES) ? sessions : []).Distinct(StringComparer.Ordinal).ToArray());
    }

    private static string[] DiscoveryPermissions(UserAccount user, IEnumerable<string> categories)
    {
        var kinds = categories.ToHashSet(StringComparer.Ordinal);
        var hasArchive = CanUseAgent(user, [PermissionIds.VIEW_LIVE_ARCHIVES]);
        var permission = kinds.Contains("user") || kinds.Contains("session") && hasArchive || !CanUseAgent(user, [PermissionIds.VIEW_RECORDINGS])
            ? PermissionIds.VIEW_LIVE_ARCHIVES : PermissionIds.VIEW_RECORDINGS;
        string[] permissions = kinds.Contains("report") ? [permission, PermissionIds.VIEW_OPERATIONS_ANALYTICS] : [permission];
        if (!CanUseAgent(user, permissions))
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        return permissions;
    }

    /// <summary>按工具参数与回合冻结时间读取内容。</summary>
    public async Task<JsonNode> ReadAsync(string ownerId, string name, JsonObject arguments, DateTime asOfUtc, CancellationToken ct, string? turnId = null)
    {
        var permissions = PermissionsFor(name, arguments);
        var actor = await UserAsync(ownerId, permissions, ct);
        var args = new AgentToolArguments(name, arguments);
        args.Validate();
        if (args.Text("sessionId") is { } sessionId && permissions.Contains(PermissionIds.VIEW_LIVE_ARCHIVES))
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
                result = await recordings.EvidenceAsync(ownerId, args.Required("evidenceId"), ct,
                    actor.Role == "Admin" || actor.Permissions.Contains(PermissionIds.VIEW_RECORDINGS));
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
            case "read_video_comments":
                var comments = await videoComments.ReadAsync(args.Text("streamerId"), args.Text("bvid"), AgentRecordingReads.Uid(args),
                    args.Text("rpid"), asOfUtc, args.Page(), ct, args.Utc("fromUtc"), args.Utc("toUtc"));
                var entries = comments.Items.Select(comment => new
                {
                    comment.StreamerId, comment.Bvid, comment.VideoTitle, comment.Rpid, comment.RootRpid, comment.ParentRpid,
                    comment.Uid, comment.Name, comment.Text, comment.PublishedAtUtc, comment.ObservedAtUtc, comment.Likes, comment.ReplyCount,
                    url = $"https://www.bilibili.com/video/{Uri.EscapeDataString(comment.Bvid)}/#reply{Uri.EscapeDataString(comment.Rpid)}"
                });
                result = AgentRecordingReads.Json(new { asOfUtc, items = entries, comments.Page, comments.Total, comments.NextPage });
                break;
            case "search_audience" when args.Text("source") == "videoComments":
                if (args.HasAny("roomId", "streamerUid", "fromUtc", "toUtc"))
                {
                    throw AgentToolArguments.Invalid();
                }
                var authors = await videoComments.SearchAuthorsAsync(AgentRecordingReads.Uid(args), args.Text("query"),
                    args.Text("streamerId"), asOfUtc, args.Page(), ct);
                result = AgentRecordingReads.Json(new { items = authors.Items.Select(author => new { kind = "user", id = author.Uid,
                    author.Uid, author.Name }), authors.Page, authors.Total, authors.NextPage, asOfUtc });
                break;
            case "search_audience":
                if (args.Text("source") is not (null or "live") || args.HasAny("streamerId"))
                {
                    throw AgentToolArguments.Invalid();
                }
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
            case "list_archive_streamers":
                result = await platformReads.StreamersAsync(args, ct);
                break;
            case "read_archive_snapshots":
                result = await platformReads.ReadAsync(args, asOfUtc, ct);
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
        var sources = result["sourceSessionIds"]?.AsArray().Select(node => node!.GetValue<string>()).ToArray() ?? [];
        await RecheckSourcesAsync(ownerId, permissions, sources, ct, ToolArchiveDependencies(name, arguments, sources));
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
            await archives.MediaAsync(sessionId, ct);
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
                await RecheckSourcesAsync(ownerId, PermissionsFor(name), receipt["sourceSessionIds"]!.AsArray().Select(s => s!.ToString()), ct, []);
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
