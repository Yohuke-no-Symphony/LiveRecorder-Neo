using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentIdentityIndex(IMongoContext context)
{
    internal const int PAGE_SIZE = 32;
    internal IMongoCollection<AgentIdentityRow> Rows => context.Collection<AgentIdentityRow>("agent_identity_rows");
    internal IMongoCollection<AgentIdentityCheckpoint> Checkpoints => context.Collection<AgentIdentityCheckpoint>("agent_identity_checkpoints");
    private static FilterDefinitionBuilder<AgentIdentityRow> Filters => Builders<AgentIdentityRow>.Filter;
    private static readonly SortDefinition<AgentIdentityRow> Recent = Builders<AgentIdentityRow>.Sort.Descending(row => row.SeenAtUtc)
        .Ascending(row => row.Kind).Ascending(row => row.SortName).Ascending(row => row.SubjectId);
    private static readonly SortDefinition<AgentIdentityRow> ByName = Builders<AgentIdentityRow>.Sort.Ascending(row => row.Kind)
        .Ascending(row => row.SortName).Ascending(row => row.SubjectId).Descending(row => row.SeenAtUtc);

    internal Task EnsureIndexesAsync(CancellationToken ct)
    {
        var keys = Builders<AgentIdentityRow>.IndexKeys;
        return Rows.Indexes.CreateManyAsync([
            new(keys.Ascending(r => r.Terms).Ascending(r => r.Kind).Ascending(r => r.SortName).Ascending(r => r.SubjectId).Descending(r => r.SeenAtUtc)),
            new(keys.Descending(r => r.SeenAtUtc).Ascending(r => r.Kind).Ascending(r => r.SortName).Ascending(r => r.SubjectId)),
            new(keys.Ascending(r => r.Kind).Descending(r => r.SeenAtUtc).Ascending(r => r.SortName).Ascending(r => r.SubjectId)),
            new(keys.Ascending(r => r.Kind).Ascending(r => r.SubjectId).Descending(r => r.SeenAtUtc)),
            new(keys.Ascending(r => r.SourceId).Ascending(r => r.Generation))], ct);
    }

    internal static string Projection(BroadcastSession session)
    {
        var parts = new StringBuilder();
        parts.Append(CultureInfo.InvariantCulture, $"{session.MediaRevision}:{session.StartedAtUtc.Ticks}:{session.EndedAtUtc?.Ticks}:{session.DirectoryPath.Length}:{session.DirectoryPath}");
        foreach (var source in session.EventSources)
        {
            parts.Append(CultureInfo.InvariantCulture, $"|{source.DirectoryPath.Length}:{source.DirectoryPath}:{source.StartOffsetMs:R}:{source.FromMs:R}:{source.ToMs:R}");
        }
        return AgentArchiveStore.Key(parts.ToString());
    }

    internal static AgentIdentityRow Row(string kind, string uid, string name, string sourceId, string generation, DateTime seen, string accountUid = "")
    {
        var normalized = name.ToUpperInvariant();
        var terms = new HashSet<string>(StringComparer.Ordinal) { "=" + normalized, "=" + uid };
        if (accountUid.Length != 0)
        {
            terms.Add("=" + accountUid);
        }
        foreach (var part in new[] { normalized, uid, accountUid })
        {
            var runes = part.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
            for (var i = 0; i < runes.Length; i++)
            {
                var token = "";
                for (var n = i; n < Math.Min(i + 3, runes.Length); n++)
                {
                    token += runes[n];
                    terms.Add("*" + token);
                }
            }
        }
        return new()
        {
            Id = AgentArchiveStore.Key($"{kind}:{sourceId}:{generation}:{uid}:{name}"), Kind = kind, SubjectId = uid, Name = name,
            SortName = normalized, AccountUid = accountUid, SourceId = sourceId, Generation = generation, Terms = terms.ToArray(), SeenAtUtc = seen
        };
    }

    internal async Task<IReadOnlyList<AgentMentionCandidate>> SearchAsync(string query, string kind, CancellationToken ct)
    {
        var output = new Dictionary<(string, string), AgentMentionCandidate>();
        var scope = Filters.Eq(row => row.Kind, kind);
        var term = query.ToUpperInvariant();
        if (term.Length == 0)
        {
            await AddAsync(scope, Recent);
            await FillRecentNamesAsync(output, ct);
        }
        else
        {
            if (AgentRecordingReads.Normalize(term) == term)
            {
                var byId = scope & Filters.Eq(row => row.SubjectId, term);
                var latest = Builders<AgentIdentityRow>.Sort.Descending(row => row.SeenAtUtc);
                await AddAsync(byId & Filters.Ne(row => row.Name, term), latest, firstOnly: true);
                if (!output.ContainsKey((kind, term)))
                {
                    await AddAsync(byId, latest, firstOnly: true);
                }
                scope &= Filters.Ne(row => row.SubjectId, term);
            }
            await AddAsync(scope & Filters.AnyEq(row => row.Terms, "=" + term), ByName);
            if (output.Count < PAGE_SIZE)
            {
                var token = string.Concat(term.EnumerateRunes().TakeLast(3));
                var text = new BsonRegularExpression(Regex.Escape(term));
                var contains = Filters.Regex(row => row.SortName, text) | Filters.Regex(row => row.SubjectId, text) | Filters.Regex(row => row.AccountUid, text);
                await AddAsync(scope & Filters.AnyEq(row => row.Terms, "*" + token) & contains, ByName);
            }
        }
        return output.Values.ToArray();

        async Task AddAsync(FilterDefinition<AgentIdentityRow> filter, SortDefinition<AgentIdentityRow> sort, bool firstOnly = false)
        {
            using var cursor = await Rows.Find(filter, new FindOptions { BatchSize = 64 }).Sort(sort)
                .Project<AgentIdentityRow>(Builders<AgentIdentityRow>.Projection.Exclude(row => row.Terms)).ToCursorAsync(ct);
            while (await cursor.MoveNextAsync(ct))
            {
                var candidates = cursor.Current.Where(row => !output.ContainsKey((row.Kind, row.SubjectId))).ToArray();
                foreach (var row in await VisibleAsync(candidates, ct, term))
                {
                    output.TryAdd((row.Kind, row.SubjectId), new(row.Kind, row.SubjectId, row.Name));
                    if (output.Count == PAGE_SIZE || firstOnly)
                    {
                        return;
                    }
                }
            }
        }
    }

    private async Task FillRecentNamesAsync(Dictionary<(string, string), AgentMentionCandidate> candidates, CancellationToken ct)
    {
        var unnamed = candidates.Values.Where(candidate => candidate.Kind == "user" && candidate.Name == candidate.Id)
            .Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        if (unnamed.Count == 0)
        {
            return;
        }
        var ids = unnamed.ToArray();
        var filter = Filters.Where(row => row.Kind == "user" && ids.Contains(row.SubjectId) && row.Name != row.SubjectId);
        using var cursor = await Rows.Find(filter, new FindOptions { BatchSize = 64 }).SortByDescending(row => row.SeenAtUtc)
            .Project<AgentIdentityRow>(Builders<AgentIdentityRow>.Projection.Exclude(row => row.Terms)).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            var matches = cursor.Current.Where(row => unnamed.Contains(row.SubjectId)).ToArray();
            foreach (var row in await VisibleAsync(matches, ct))
            {
                if (unnamed.Remove(row.SubjectId))
                {
                    candidates[(row.Kind, row.SubjectId)] = new(row.Kind, row.SubjectId, row.Name);
                }
            }
            if (unnamed.Count == 0)
            {
                return;
            }
        }
    }

    internal async Task<(string[] SessionIds, Dictionary<string, string> StreamerUids)> BindAsync(
        IReadOnlyCollection<AgentMentionCandidate> requested, CancellationToken ct)
    {
        var streamerUids = new Dictionary<string, string>(StringComparer.Ordinal);
        if (requested.Count == 0)
        {
            return ([], streamerUids);
        }
        var pending = requested.ToHashSet();
        var origins = new HashSet<string>(StringComparer.Ordinal);
        var filter = Filters.Or(pending.Select(item => Filters.Where(row => row.Kind == item.Kind &&
            row.SubjectId == item.Id && row.Name == item.Name)));
        using var cursor = await Rows.Find(filter, new FindOptions { BatchSize = 64 }).SortByDescending(row => row.SeenAtUtc)
            .Project<AgentIdentityRow>(Builders<AgentIdentityRow>.Projection.Exclude(row => row.Terms)).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var row in await VisibleAsync(cursor.Current.ToArray(), ct))
            {
                if (!pending.Remove(new(row.Kind, row.SubjectId, row.Name)))
                {
                    continue;
                }
                if (row.Kind == "user")
                {
                    origins.Add(row.SourceId);
                }
                else if (row.Kind == "room" && row.AccountUid.Length > 0)
                {
                    streamerUids[row.SubjectId] = row.AccountUid;
                }
            }
            if (pending.Count == 0)
            {
                return (origins.ToArray(), streamerUids);
            }
        }
        throw AgentToolArguments.Invalid();
    }

    private async Task<IReadOnlyList<AgentIdentityRow>> VisibleAsync(AgentIdentityRow[] rows, CancellationToken ct,
        string? displayQuery = null, bool requireCollection = false)
    {
        var sessionIds = rows.Where(r => r.Kind == "user").Select(r => r.SourceId).Distinct().ToArray();
        var streamerIds = rows.Where(r => r.Kind == "room").Select(r => r.SourceId).Distinct().ToArray();
        var sessions = context.Collection<BroadcastSession>("sessions");
        var visible = Builders<BroadcastSession>.Filter.Where(s => !s.IsHidden && !s.IsTrashed && s.ProjectionReady);
        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        if (sessionIds.Length > 0)
        {
            var now = DateTime.UtcNow;
            var current = await sessions.Find(visible & Builders<BroadcastSession>.Filter.Where(s =>
                sessionIds.Contains(s.Id) && s.CreatedAtUtc <= now && s.StartedAtUtc < now)).ToListAsync(ct);
            if (requireCollection)
            {
                var ids = current.Select(row => row.StreamerId).Distinct(StringComparer.Ordinal).ToArray();
                var allowed = await context.Collection<Streamer>("streamers").Find(row =>
                    ids.Contains(row.Id) && row.DataCollectionEnabled == true).Project(row => row.Id).ToListAsync(ct);
                var sources = allowed.ToHashSet(StringComparer.Ordinal);
                current.RemoveAll(row => !sources.Contains(row.StreamerId));
            }
            var stamps = await Checkpoints.Find(s => sessionIds.Contains(s.Id)).Project(s => new { s.Id, s.Generation, s.Projection }).ToListAsync(ct);
            var projections = current.ToDictionary(s => s.Id, Projection);
            foreach (var stamp in stamps.Where(s => projections.GetValueOrDefault(s.Id) == s.Projection))
            {
                active[stamp.Id] = stamp.Generation;
            }
        }
        var currentRooms = new Dictionary<string, Streamer>(StringComparer.Ordinal);
        if (streamerIds.Length > 0)
        {
            var streamers = await context.Collection<Streamer>("streamers").Find(s => streamerIds.Contains(s.Id)).ToListAsync(ct);
            var retired = streamers.Where(s => !s.IsMonitored).Select(s => s.Id).ToArray();
            var historical = new HashSet<string>(StringComparer.Ordinal);
            if (retired.Length > 0)
            {
                using var cursor = await sessions.DistinctAsync(s => s.StreamerId, visible & Builders<BroadcastSession>.Filter.In(s => s.StreamerId, retired), cancellationToken: ct);
                historical.UnionWith(await cursor.ToListAsync(ct));
            }
            foreach (var room in streamers.Where(s => s.IsMonitored || historical.Contains(s.Id)))
            {
                currentRooms[room.Id] = room;
            }
        }
        var result = new List<AgentIdentityRow>();
        foreach (var row in rows)
        {
            if (row.Kind == "user")
            {
                if (active.GetValueOrDefault(row.SourceId) == row.Generation)
                {
                    result.Add(row);
                }
            }
            else if (currentRooms.TryGetValue(row.SourceId, out var room) && row.Generation == RoomGeneration(room))
            {
                if (displayQuery is not null && (displayQuery.Length == 0 || row.SubjectId.Contains(displayQuery, StringComparison.Ordinal) ||
                    row.AccountUid.Contains(displayQuery, StringComparison.Ordinal)))
                {
                    var currentName = string.IsNullOrWhiteSpace(room.Name) ? row.SubjectId : room.Name;
                    if (row.Name != currentName)
                    {
                        continue;
                    }
                }
                result.Add(row);
            }
        }
        return result;
    }

    internal Task<IReadOnlyList<AgentIdentityRow>> VisibleUsersAsync(AgentIdentityRow[] rows, CancellationToken ct,
        bool requireCollection = false) => VisibleAsync(rows, ct, requireCollection: requireCollection);

    internal static string RoomGeneration(Streamer room) => AgentArchiveStore.Key($"{room.RoomId}:{room.Uid}");
}
