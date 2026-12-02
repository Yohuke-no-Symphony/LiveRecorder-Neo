using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsMedalAggregation(DateTime asOfUtc, int refreshAfterDays,
    IReadOnlyDictionary<string, string> streamerByRoom, IReadOnlySet<string> archivedStreamers)
{
    private const int UNKNOWN = -1;
    private const int NO_MEDAL = 0;
    private readonly HashSet<string> reportStreamers = streamerByRoom.Values.ToHashSet(StringComparer.Ordinal);
    private readonly Dictionary<string, OperationsMedalStreamerAccumulator> streamers = new(StringComparer.Ordinal);
    private readonly Dictionary<int, OperationsMedalLevelGroup> streamerLevels = [];
    private readonly Dictionary<int, OperationsMedalLevelGroup> highestLevels = [];
    private long totalUsers;
    private long coveredUsers;
    private long staleUsers;
    private DateTime? firstObservedAtUtc;
    private DateTime? lastObservedAtUtc;

    internal void Add(OperationsAnalyticsRankingItem user, AudienceMedalSnapshot? snapshot)
    {
        totalUsers++;
        var badges = new Dictionary<string, AudienceMedalBadge>(StringComparer.Ordinal);
        var missing = UNKNOWN;
        if (snapshot is { Status: "Complete" or "Partial" or "WornOnly" } && snapshot.ObservedAtUtc <= asOfUtc)
        {
            coveredUsers++;
            if ((asOfUtc - snapshot.ObservedAtUtc).TotalDays >= refreshAfterDays)
            {
                staleUsers++;
            }
            if (firstObservedAtUtc is null || snapshot.ObservedAtUtc < firstObservedAtUtc)
            {
                firstObservedAtUtc = snapshot.ObservedAtUtc;
            }
            if (lastObservedAtUtc is null || snapshot.ObservedAtUtc > lastObservedAtUtc)
            {
                lastObservedAtUtc = snapshot.ObservedAtUtc;
            }
            missing = snapshot.Status == "Complete" ? NO_MEDAL : UNKNOWN;
            foreach (var badge in snapshot.Medals)
            {
                if (IsUid(badge.TargetUid) && badge.Level > 0 &&
                    (!badges.TryGetValue(badge.TargetUid, out var previous) || badge.Level > previous.Level))
                {
                    badges[badge.TargetUid] = badge;
                }
            }
            foreach (var badge in badges.Values)
            {
                if (!streamers.TryGetValue(badge.TargetUid, out var streamer))
                {
                    streamer = new();
                    streamers.Add(badge.TargetUid, streamer);
                }
                streamer.Add(badge, Band(badge.Level), snapshot.ObservedAtUtc);
            }
        }

        var highest = badges.Count == 0 ? missing : Band(badges.Values.Max(badge => badge.Level));
        AddSample(highestLevels, highest, user.ObservedAmount, user.InteractionCount);
        foreach (var group in user.Rooms.GroupBy(room => StreamerFor(room.RoomId), StringComparer.Ordinal))
        {
            var level = !IsUid(group.Key) ? UNKNOWN :
                badges.TryGetValue(group.Key, out var badge) ? Band(badge.Level) : missing;
            AddSample(streamerLevels, level, group.Sum(room => room.ObservedAmount), group.Sum(room => room.InteractionCount));
        }
    }

    internal OperationsMedalInsights Build()
    {
        var rows = streamers.Select(entry => entry.Value.Build(entry.Key, Scope(entry.Key), coveredUsers))
            .OrderByDescending(row => row.Users).ThenBy(row => row.StreamerUid, StringComparer.Ordinal).ToArray();
        return new(asOfUtc, totalUsers, coveredUsers, staleUsers, firstObservedAtUtc, lastObservedAtUtc, rows,
            Ordered(streamerLevels), Ordered(highestLevels));
    }

    private string StreamerFor(string roomId) =>
        streamerByRoom.TryGetValue(roomId, out var key) && !string.IsNullOrWhiteSpace(key) ? key : "room:" + roomId;

    private string Scope(string uid) => reportStreamers.Contains(uid) ? "Report" :
        archivedStreamers.Contains(uid) ? "Archived" : "Unmatched";

    private static bool IsUid(string uid) =>
        long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
        value > 0 && value.ToString(CultureInfo.InvariantCulture) == uid;

    private static int Band(int level) => (level - 1) / 10 * 10 + 1;

    private static OperationsMedalLevelGroup[] Ordered(Dictionary<int, OperationsMedalLevelGroup> groups) =>
        groups.OrderBy(pair => pair.Key == UNKNOWN ? int.MaxValue : pair.Key).Select(pair => pair.Value).ToArray();

    private static void AddSample(Dictionary<int, OperationsMedalLevelGroup> groups, int band, decimal amount, long interactions)
    {
        if (!groups.TryGetValue(band, out var totals))
        {
            var kind = band switch { UNKNOWN => "Unknown", NO_MEDAL => "NoMedal", _ => "Level" };
            totals = new(kind, band > 0 ? band : null, 0, 0, 0, 0);
        }
        groups[band] = totals with
        {
            Samples = totals.Samples + 1,
            PayingSamples = totals.PayingSamples + (amount > 0 ? 1 : 0),
            ObservedAmount = totals.ObservedAmount + amount,
            Interactions = totals.Interactions + interactions
        };
    }
}
