using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentRecordingReads(IMongoContext context, AgentArchiveStore archives)
{
    internal const int PAGE_SIZE = 32;

    internal IFindFluent<BroadcastSession, BroadcastSession> Sessions(AgentToolArguments query, DateTime asOfUtc)
    {
        var from = query.Utc("fromUtc");
        var to = query.Utc("toUtc");
        if (from is not null && to <= from)
        {
            throw AgentToolArguments.Invalid();
        }
        var end = to < asOfUtc ? to.Value : asOfUtc;
        var filters = Builders<BroadcastSession>.Filter;
        var filter = filters.Where(session => session.ProjectionReady && !session.IsHidden && !session.IsTrashed &&
            session.CreatedAtUtc <= asOfUtc && session.StartedAtUtc < end);
        if (from is { } start)
        {
            filter &= filters.Where(session => session.EndedAtUtc == null || session.EndedAtUtc > start);
        }
        if (query.Text("roomId") is { } room)
        {
            if (!long.TryParse(room, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
            {
                throw AgentToolArguments.Invalid();
            }
            filter &= filters.Eq(session => session.RoomId, number);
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
        var rows = await Sessions(query, asOfUtc).Skip((page - 1) * PAGE_SIZE).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var items = await DescribeAsync(rows.Take(PAGE_SIZE).ToArray(), asOfUtc, ct);
        return Json(new { items, asOfUtc, nextPage = rows.Count > PAGE_SIZE ? page + 1 : (int?)null, sourceSessionIds = items.Select(s => s.Id) });
    }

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

    internal async Task<JsonNode> EvidenceAsync(string ownerId, string evidenceId, CancellationToken ct)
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
        var pattern = Yohuke.LiveRecorder.Application.Library.TranslationDanmuPattern.Create(pinned.Pattern);
        await foreach (var item in archives.ReadAsync(source, pinned.AsOfUtc, ct))
        {
            var offset = item.OffsetMs + source.OffsetMs;
            if (item.Sequence == sequence && item.OffsetMs >= source.FromMs && (source.ToMs is null || item.OffsetMs < source.ToMs) &&
                offset >= 0 && offset < pinned.EndMs)
            {
                var kind = item.Kind == "Danmu" && pattern.IsMatch(item.Text) ? "Translation" : item.Kind;
                evidence = Event(pinned, index, item, offset, kind);
            }
        }
        if (evidence is null)
        {
            throw AgentToolArguments.Invalid();
        }
        var recordings = await DescribeAsync([detail.Session], pinned.AsOfUtc, ct);
        return Json(new { recordings, item = evidence, pinned.AsOfUtc, sourceSessionIds = new[] { pinned.SessionId } });
    }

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
        using var cursor = await Sessions(query, asOfUtc).ToCursorAsync(ct);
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

    internal static string? Normalize(string? text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
        ? id.ToString(CultureInfo.InvariantCulture) : null;

    private static (double From, double To) Range(AgentToolArguments query, DateTime started, double duration)
    {
        var from = query.Utc("fromUtc");
        var to = query.Utc("toUtc");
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
