using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentAudienceDirectory(AgentArchiveStore archives)
{
    internal async Task<(List<AgentMentionCandidate> Users, List<string> Sessions)> FindAsync(
        IFindFluent<BroadcastSession, BroadcastSession> sessions, string ownerId, AgentToolArguments query, DateTime asOfUtc,
        CancellationToken ct, string? turnId = null)
    {
        var users = new Dictionary<string, AgentMentionCandidate>(StringComparer.Ordinal);
        var usedSessions = new List<string>();
        var term = query.Text("query") ?? "";
        var viewerUid = AgentRecordingReads.Uid(query);
        using var cursor = await sessions.ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var session in cursor.Current)
            {
                var names = await FrozenNamesAsync(ownerId, session, query, viewerUid, asOfUtc, ct, turnId);
                usedSessions.Add(session.Id);
                foreach (var (uid, aliases) in names)
                {
                    var match = uid.Contains(term, StringComparison.Ordinal) ? aliases[^1]
                        : aliases.LastOrDefault(name => name.Equals(term, StringComparison.OrdinalIgnoreCase))
                            ?? aliases.LastOrDefault(name => name.Contains(term, StringComparison.OrdinalIgnoreCase));
                    if (match is not null)
                    {
                        users.TryAdd(uid, new("user", uid, match));
                    }
                }
            }
        }
        return (users.Values.OrderBy(user => user.Id == term || user.Name.Equals(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(user => user.Name, StringComparer.OrdinalIgnoreCase).ThenBy(user => user.Id, StringComparer.Ordinal).ToList(), usedSessions);
    }

    private async Task<Dictionary<string, List<string>>> FrozenNamesAsync(string ownerId, BroadcastSession session, AgentToolArguments query,
        string? viewerUid, DateTime asOfUtc, CancellationToken ct, string? turnId)
    {
        var pin = await archives.PinAsync(ownerId, session.Id, asOfUtc, ct, turnId);
        var names = new Dictionary<string, List<string>>();
        var from = Math.Max(0, (query.Utc("fromUtc") - session.StartedAtUtc)?.TotalMilliseconds ?? 0);
        var to = Math.Min(pin.EndMs, (query.Utc("toUtc") - session.StartedAtUtc)?.TotalMilliseconds ?? pin.EndMs);
        foreach (var source in pin.Sources)
        {
            await foreach (var item in archives.ReadAsync(source, asOfUtc, ct))
            {
                var offset = item.OffsetMs + source.OffsetMs;
                if (offset >= from && offset < to && item.OffsetMs >= source.FromMs && (source.ToMs is null || item.OffsetMs < source.ToMs))
                {
                    Remember(names, item, viewerUid);
                }
            }
        }
        return names;
    }

    private static void Remember(Dictionary<string, List<string>> names, RecordedEventEnvelope item, string? viewerUid)
    {
        if (!AnalyticsAudienceIdentity.IsInteraction(item.Kind) || AgentRecordingReads.Normalize(item.UserId) is not { } uid ||
            viewerUid is not null && uid != viewerUid)
        {
            return;
        }
        var name = AnalyticsAudienceIdentity.NameOrNull(item.UserName);
        if (!names.TryGetValue(uid, out var aliases))
        {
            names.Add(uid, [name ?? uid]);
        }
        else if (name is not null && name != aliases[^1])
        {
            aliases.Remove(name);
            aliases.Add(name);
        }
    }

}
