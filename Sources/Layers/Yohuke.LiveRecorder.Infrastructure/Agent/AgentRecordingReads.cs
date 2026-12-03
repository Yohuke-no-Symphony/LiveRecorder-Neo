using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed partial class AgentRecordingReads(IMongoContext context, AgentArchiveStore archives)
{
    internal const int PAGE_SIZE = 32;

    private static FilterDefinition<BroadcastSession> VisibleAt(DateTime asOfUtc, DateTime? startedBefore = null, bool mediaOnly = false)
    {
        var end = startedBefore ?? asOfUtc;
        var visible = mediaOnly ? LibraryService.AvailableMedia & Builders<BroadcastSession>.Filter.Where(session => !session.IsHidden)
            : SessionArchiveService.Visible;
        return visible & Builders<BroadcastSession>.Filter.Where(session =>
            session.CreatedAtUtc <= asOfUtc && session.StartedAtUtc < end);
    }

    internal async Task<IFindFluent<BroadcastSession, BroadcastSession>> SessionsAsync(AgentToolArguments query, DateTime asOfUtc, CancellationToken ct)
    {
        var from = query.Utc("fromUtc");
        var to = query.Utc("toUtc");
        if (from is not null && to <= from)
        {
            throw AgentToolArguments.Invalid();
        }
        var end = to < asOfUtc ? to.Value : asOfUtc;
        var filters = Builders<BroadcastSession>.Filter;
        var filter = VisibleAt(asOfUtc, end);
        if (from is { } start)
        {
            filter &= filters.Where(session => session.EndedAtUtc == null || session.EndedAtUtc > start);
        }
        if (query.Text("roomId") is { } room)
        {
            var number = ParsePositiveId(room) ?? throw AgentToolArguments.Invalid();
            filter &= filters.Eq(session => session.RoomId, number);
        }
        if (query.Text("streamerUid") is { } streamerUid)
        {
            var account = ParsePositiveId(streamerUid) ?? throw AgentToolArguments.Invalid();
            var streamerIds = await context.Collection<Streamer>("streamers").Find(streamer => streamer.Uid == account)
                .Project(streamer => streamer.Id).ToListAsync(ct);
            filter &= filters.In(session => session.StreamerId, streamerIds);
        }
        if (query.Text("sessionId") is { } id)
        {
            filter &= filters.Eq(session => session.Id, id);
        }
        return context.Collection<BroadcastSession>("sessions").Find(filter).SortByDescending(session => session.StartedAtUtc).ThenBy(session => session.Id);
    }

    internal async Task<JsonNode> ListAsync(AgentToolArguments query, DateTime asOfUtc, CancellationToken ct)
    {
        var page = query.Page();
        var sessions = await SessionsAsync(query, asOfUtc, ct);
        var rows = await sessions.Skip((page - 1) * PAGE_SIZE).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var items = await DescribeAsync(rows.Take(PAGE_SIZE).ToArray(), asOfUtc, ct);
        return Json(new { items, asOfUtc, nextPage = rows.Count > PAGE_SIZE ? page + 1 : (int?)null, sourceSessionIds = items.Select(s => s.Id) });
    }

    internal async Task<IReadOnlyList<AgentMentionCandidate>> FindMentionsAsync(string term, CancellationToken ct, bool mediaOnly = false)
    {
        var now = DateTime.UtcNow;
        var filters = Builders<BroadcastSession>.Filter;
        var visible = VisibleAt(now, mediaOnly: mediaOnly);
        var sessions = context.Collection<BroadcastSession>("sessions");
        var rows = new List<BroadcastSession>(PAGE_SIZE);
        if (term.Length == 0)
        {
            await AddAsync(visible);
        }
        else
        {
            var escaped = Regex.Escape(term);
            var exact = new BsonRegularExpression("^" + escaped + "$", "i");
            await AddAsync(visible & (filters.Regex(s => s.Title, exact) | filters.Regex(s => s.Id, exact)));
            if (rows.Count < PAGE_SIZE)
            {
                var contains = new BsonRegularExpression(escaped, "i");
                var ids = rows.Select(row => row.Id).ToArray();
                await AddAsync(visible & filters.Nin(s => s.Id, ids) & (filters.Regex(s => s.Title, contains) | filters.Regex(s => s.Id, contains)));
            }
        }
        var descriptions = await DescribeAsync(rows, now, ct);
        return descriptions.Select(s => new AgentMentionCandidate("session", s.Id, MentionName(s.Title, s.Id),
            s.StreamerName, s.StartedAtUtc)).ToArray();

        async Task AddAsync(FilterDefinition<BroadcastSession> filter)
        {
            var projection = Builders<BroadcastSession>.Projection.Include(s => s.Id).Include(s => s.Title).Include(s => s.StartedAtUtc)
                .Include(s => s.StreamerId).Include(s => s.RoomId);
            rows.AddRange(await sessions.Find(filter).SortByDescending(s => s.StartedAtUtc).ThenBy(s => s.Id)
                .Limit(PAGE_SIZE - rows.Count).Project<BroadcastSession>(projection).ToListAsync(ct));
        }
    }

    internal async Task<string[]> BindMentionsAsync(AgentMentionCandidate[] bindings, CancellationToken ct, bool mediaOnly = false)
    {
        var ids = bindings.Select(item => item.Id).Distinct(StringComparer.Ordinal).ToArray();
        var filter = VisibleAt(DateTime.UtcNow, mediaOnly: mediaOnly) & Builders<BroadcastSession>.Filter.In(s => s.Id, ids);
        var rows = await context.Collection<BroadcastSession>("sessions").Find(filter).Project(s => new { s.Id, s.Title }).ToListAsync(ct);
        if (rows.Count != ids.Length)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
        var names = rows.ToDictionary(s => s.Id, s => MentionName(s.Title, s.Id));
        if (bindings.Any(item => item.Name != names[item.Id]))
        {
            throw AgentToolArguments.Invalid();
        }
        return ids;
    }

    private static string MentionName(string title, string id) => string.IsNullOrWhiteSpace(title) ? id : title;

    internal async Task<JsonNode> EventsAsync(string ownerId, AgentToolArguments query, DateTime asOfUtc, CancellationToken ct, string? turnId)
    {
        var sessionId = query.Required("sessionId");
        var detail = await archives.VisibleAsync(sessionId, ct);
        var pinned = await archives.PinAsync(ownerId, sessionId, asOfUtc, ct, turnId);
        var (start, end) = Range(query, detail.Session.StartedAtUtc, pinned.EndMs);
        var kind = query.Text("kind");
        var uid = Uid(query);
        var term = query.Text("query");
        var page = query.Page();
        var skip = (page - 1) * PAGE_SIZE;
        var items = new List<JsonNode>(PAGE_SIZE + 1);
        var pattern = Yohuke.LiveRecorder.Application.Library.TranslationDanmuPattern.Create(pinned.Pattern);
        for (var i = 0; i < pinned.Sources.Length; i++)
        {
            var source = pinned.Sources[i];
            await foreach (var item in archives.ReadAsync(source, asOfUtc, ct))
            {
                var offset = item.OffsetMs + source.OffsetMs;
                if (offset < start || offset >= end || item.OffsetMs < source.FromMs || source.ToMs is { } until && item.OffsetMs >= until ||
                    uid is not null && Normalize(item.UserId) != uid || term is not null && !item.Text.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var type = item.Kind == "Danmu" && pattern.IsMatch(item.Text) ? "Translation" : item.Kind;
                if (kind is not null && !string.Equals(kind, type, StringComparison.OrdinalIgnoreCase) || skip-- > 0)
                {
                    continue;
                }
                if (items.Count <= PAGE_SIZE)
                {
                    items.Add(Event(pinned, i, item, offset, type));
                }
            }
        }
        var recordings = await DescribeAsync([detail.Session], asOfUtc, ct);
        return Json(new { recordings, items = items.Take(PAGE_SIZE), nextPage = items.Count > PAGE_SIZE ? page + 1 : (int?)null,
            asOfUtc, sourceSessionIds = new[] { sessionId }, sourceId = pinned.Id });
    }

    internal async Task<JsonNode> EvidenceAsync(string ownerId, string evidenceId, CancellationToken ct, bool mayPlay = true)
    {
        var parts = evidenceId.Split(':');
        if (parts.Length != 3 || !int.TryParse(parts[1], out var index) || !long.TryParse(parts[2], out var sequence))
        {
            throw AgentToolArguments.Invalid();
        }
        var pinned = await context.Collection<AgentSourceSnapshot>("agent_source_snapshots").Find(s => s.Id == parts[0] && s.OwnerId == ownerId)
            .FirstOrDefaultAsync(ct) ?? throw AgentToolArguments.Invalid();
        var detail = await archives.VisibleAsync(pinned.SessionId, ct);
        if (detail.Session.MediaRevision != pinned.Revision)
        {
            throw new InfrastructureException(MessageCode.SESSION_CONFIGURATION_CHANGED, 409);
        }
        if ((uint)index >= pinned.Sources.Length)
        {
            throw AgentToolArguments.Invalid();
        }
        var source = pinned.Sources[index];
        JsonNode? evidence = null;
        var visibleInFeed = false;
        var pattern = Yohuke.LiveRecorder.Application.Library.TranslationDanmuPattern.Create(pinned.Pattern);
        await foreach (var item in archives.ReadAsync(source, pinned.AsOfUtc, ct))
        {
            var offset = item.OffsetMs + source.OffsetMs;
            if (item.Sequence == sequence && item.OffsetMs >= source.FromMs && (source.ToMs is null || item.OffsetMs < source.ToMs) &&
                offset >= 0 && offset < pinned.EndMs)
            {
                var kind = item.Kind == "Danmu" && pattern.IsMatch(item.Text) ? "Translation" : item.Kind;
                evidence = Event(pinned, index, item, offset, kind);
                visibleInFeed = PlaybackEventIdentity.IncludesKind(null, item.Kind);
            }
        }
        if (evidence is null)
        {
            throw AgentToolArguments.Invalid();
        }
        var recordings = await DescribeAsync([detail.Session], pinned.AsOfUtc, ct);
        var offsetMs = evidence["offsetMs"]!.GetValue<double>();
        var playback = mayPlay && detail.Session.MediaState == SessionMediaState.Available;
        var url = playback ? PlaybackUrl(pinned.SessionId, offsetMs)
            : FormattableString.Invariant($"/archives/live/{Uri.EscapeDataString(pinned.SessionId)}?at={Math.Floor(offsetMs):0}");
        if (visibleInFeed)
        {
            var projectedSequence = checked(SessionEventReader.SequencePrefix(detail.Session, index) + sequence);
            url += FormattableString.Invariant($"&event={projectedSequence}");
            if (playback)
            {
                url += FormattableString.Invariant($"&revision={pinned.Revision}");
            }
        }
        return Json(new { recordings, item = evidence, url, pinned.AsOfUtc, sourceSessionIds = new[] { pinned.SessionId } });
    }

    internal async Task<JsonNode> PlaybackLinkAsync(string ownerId, AgentToolArguments args, DateTime asOfUtc, CancellationToken ct)
    {
        if (args.Text("evidenceId") is { } evidenceId)
        {
            return await EvidenceAsync(ownerId, evidenceId, ct);
        }
        var id = args.Required("sessionId");
        var offsetMs = args.Offset("offsetMs");
        var detail = await archives.MediaAsync(id, ct);
        var duration = (asOfUtc - detail.Session.StartedAtUtc).TotalMilliseconds;
        if (detail.Session.EndedAtUtc.HasValue)
        {
            duration = Math.Min(duration, detail.DurationMs);
        }
        if (detail.Session.CreatedAtUtc > asOfUtc || offsetMs >= duration)
        {
            throw AgentToolArguments.Invalid();
        }
        return Json(new { url = PlaybackUrl(id, offsetMs), sessionId = id, offsetMs, sourceSessionIds = new[] { id } });
    }

    private static string PlaybackUrl(string id, double offsetMs) =>
        FormattableString.Invariant($"/sessions/{Uri.EscapeDataString(id)}?at={Math.Floor(offsetMs):0}");

    internal async Task<JsonNode> StatsAsync(string ownerId, AgentToolArguments query, DateTime asOfUtc, CancellationToken ct, string? turnId)
    {
        var uid = Uid(query);
        var danmu = 0L;
        var gifts = 0L;
        var guard = 0L;
        var sc = 0L;
        var redPackets = 0L;
        var amount = 0m;
        var sessions = new List<string>();
        var citedSessions = new List<BroadcastSession>();
        var missingArchives = 0;
        var gaps = 0L;
        var users = new HashSet<string>(StringComparer.Ordinal);
        var payers = new HashSet<string>(StringComparer.Ordinal);
        var selection = await SessionsAsync(query, asOfUtc, ct);
        using var cursor = await selection.ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var session in cursor.Current)
            {
                var pinned = await archives.PinAsync(ownerId, session.Id, asOfUtc, ct, turnId);
                var (start, end) = Range(query, session.StartedAtUtc, pinned.EndMs);
                if (end <= start)
                {
                    continue;
                }
                var result = await archives.MetricsAsync(pinned, start, end, ct);
                var report = result.Report;
                sessions.Add(session.Id);
                if (citedSessions.Count < PAGE_SIZE)
                {
                    citedSessions.Add(session);
                }
                missingArchives += pinned.Sources.Count(source => source.Length == 0);
                gaps += report.CoverageGaps;
                if (uid is not null)
                {
                    report = new AnalyticsReportBuilder().Build(
                        result.Accumulator.Interactions.Where(row => Normalize(row.UserId) == uid).ToArray(),
                        result.Accumulator.Money.Where(row => Normalize(row.UserId) == uid).ToArray(), report.CoverageGaps);
                }
                danmu += report.DanmuCount;
                gifts += report.GiftCount;
                guard += report.GuardCount;
                sc += report.SuperChatCount;
                redPackets += report.RedPocketCount;
                amount += report.ObservedAmount;
                foreach (var user in report.TopUsers)
                {
                    if (Normalize(user.UserId) is not { } id)
                    {
                        continue;
                    }
                    users.Add(id);
                    if (user.PaidAmount > 0)
                    {
                        payers.Add(id);
                    }
                }
            }
        }
        var recordings = await DescribeAsync(citedSessions, asOfUtc, ct);
        return Json(new { uid, asOfUtc, sessions = sessions.Count, missingArchives, coverageGaps = gaps, danmuCount = danmu,
            giftCount = gifts, guardCount = guard, superChatCount = sc, redPocketCount = redPackets, observedAmount = amount,
            interactionUsers = users.Count, payingUsers = payers.Count, recordings, sourceSessionIds = sessions });
    }

    private async Task<AgentRecordingReference[]> DescribeAsync(IReadOnlyList<BroadcastSession> sessions, DateTime asOfUtc, CancellationToken ct)
    {
        if (sessions.Count == 0)
        {
            return [];
        }
        var streamerIds = sessions.Select(session => session.StreamerId).Distinct().ToArray();
        var streamers = await context.Collection<Streamer>("streamers").Find(streamer => streamerIds.Contains(streamer.Id))
            .Project(streamer => new { streamer.Id, streamer.Name }).ToListAsync(ct);
        var names = streamers.ToDictionary(streamer => streamer.Id, streamer => streamer.Name);
        return sessions.Select(session => new AgentRecordingReference(
            session.Id, session.Title, session.RoomId.ToString(CultureInfo.InvariantCulture), session.StreamerId,
            names.GetValueOrDefault(session.StreamerId), session.StartedAtUtc,
            session.EndedAtUtc <= asOfUtc ? session.EndedAtUtc : null, session.MediaRevision)).ToArray();
    }

    internal static string? Uid(AgentToolArguments query) => query.Text("uid") is { } id ? Normalize(id) ?? throw AgentToolArguments.Invalid() : null;

    internal static string? Normalize(string? text) => ParsePositiveId(text)?.ToString(CultureInfo.InvariantCulture);

    private static long? ParsePositiveId(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static (double From, double To) Range(AgentToolArguments query, DateTime started, double duration)
    {
        var from = query.Utc("fromUtc");
        var to = query.Utc("toUtc");
        var startMs = query.OptionalOffset("startMs");
        var endMs = query.OptionalOffset("endMs");
        if (startMs is not null || endMs is not null)
        {
            if (from is not null || to is not null || endMs <= (startMs ?? 0) || endMs > duration)
            {
                throw AgentToolArguments.Invalid();
            }
            return (startMs ?? 0, endMs ?? duration);
        }
        if (from is not null && to <= from)
        {
            throw AgentToolArguments.Invalid();
        }
        return (Math.Max(0, (from - started)?.TotalMilliseconds ?? 0), Math.Min(duration, (to - started)?.TotalMilliseconds ?? duration));
    }

    private static JsonNode Event(AgentSourceSnapshot snapshot, int index, RecordedEventEnvelope item, double offset, string kind) =>
        Json(new { evidenceId = $"{snapshot.Id}:{index}:{item.Sequence}", snapshot.SessionId, offsetMs = offset, kind,
            uid = Normalize(item.UserId), item.UserName, item.Text, item.Quantity, item.Amount, item.PriceSource });

    internal static JsonNode Json<T>(T value) => JsonSerializer.SerializeToNode(value, JsonFiles.Options)!;
}
