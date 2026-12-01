using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsActivityAggregation
{
    private readonly IReadOnlyDictionary<string, long> roomOrder;
    private readonly TimeSpan crossRoomWindow;
    private readonly TimeSpan continuousGap;
    private readonly int revisitDays;
    private readonly DateOnly completeThrough;
    private readonly Dictionary<string, OperationsAnalyticsActivityUserAccumulator> users = new(StringComparer.Ordinal);
    private readonly Queue<OperationsAnalyticsActivityEvent> recentEvents = new();
    private readonly Dictionary<int, long> activeDays = [];
    private readonly Dictionary<int, long> activeSessions = [];
    private readonly Dictionary<(string RoomId, string OtherRoomId), long> roomPairs = [];
    private readonly Dictionary<string, (OperationsAnalyticsActivityCohortAccumulator Single, OperationsAnalyticsActivityCohortAccumulator Multi)> roomCohorts;
    private readonly Dictionary<string, long> speakingUsersByRoom = new(StringComparer.Ordinal);
    private readonly long[] continuousSegments = new long[OperationsAnalyticsActivityUserAccumulator.ContinuousBandStarts.Count];
    private readonly long[] continuousUsers = new long[OperationsAnalyticsActivityUserAccumulator.ContinuousBandStarts.Count];
    private readonly OperationsAnalyticsPaymentCohortAccumulator[] stickinessPayments =
        [new("0"), new("1"), new("2-3"), new("4-7"), new("8+")];
    private readonly OperationsAnalyticsPaymentCohortAccumulator[] crossRoomPayments =
        [new("NoDanmu"), new("SingleRoom"), new("MultiRoom"), new("ShortWindow")];
    private readonly OperationsAnalyticsActivitySampling samples = new();
    private long eligibleUsers;
    private long returningUsers;

    internal OperationsAnalyticsActivityAggregation(OperationsAnalyticsParameters parameters, DateOnly endDate, DateTime? asOfUtc,
        TimeZoneInfo zone, IReadOnlyDictionary<string, long> roomOrder)
    {
        this.roomOrder = roomOrder;
        crossRoomWindow = TimeSpan.FromMinutes(parameters.CrossRoomWindowMinutes);
        continuousGap = TimeSpan.FromMinutes(parameters.ContinuousGapMinutes);
        revisitDays = parameters.RevisitDays;
        completeThrough = endDate;
        if (asOfUtc is { } observed)
        {
            var currentDay = OperationsAnalyticsCalendar.GetOperatingDate(observed, zone, parameters.OperatingDayStartMinute);
            if (currentDay <= completeThrough)
            {
                completeThrough = currentDay == DateOnly.MinValue ? currentDay : currentDay.AddDays(-1);
            }
        }
        roomCohorts = roomOrder.Keys.ToDictionary(id => id,
            _ => (new OperationsAnalyticsActivityCohortAccumulator(), new OperationsAnalyticsActivityCohortAccumulator()), StringComparer.Ordinal);
    }

    internal void AddSession(string uid, string roomId) => GetUser(uid).AddSession(roomId);

    internal void AddDanmu(OperationsAnalyticsActivityEvent item)
    {
        if (item.UserId is not { } uid)
        {
            return;
        }

        var user = GetUser(uid);
        if (roomOrder.Count > 1)
        {
            AddCrossRoom(user, item);
        }
        user.AddDanmu(item, revisitDays, continuousGap);
    }

    private void AddCrossRoom(OperationsAnalyticsActivityUserAccumulator user, OperationsAnalyticsActivityEvent item)
    {
        var cutoff = item.OccurredAtUtc.Ticks - crossRoomWindow.Ticks;
        while (recentEvents.TryPeek(out var oldest) && oldest.OccurredAtUtc.Ticks < cutoff)
        {
            recentEvents.Dequeue();
            var recentRooms = users[oldest.UserId!].RecentByRoom;
            if (recentRooms.TryGetValue(oldest.RoomId, out var latest) && latest.Equals(oldest))
            {
                recentRooms.Remove(oldest.RoomId);
            }
        }

        foreach (var (roomId, previous) in user.RecentByRoom)
        {
            if (roomId != item.RoomId)
            {
                var pair = roomOrder[roomId] < roomOrder[item.RoomId] ? (roomId, item.RoomId) : (item.RoomId, roomId);
                user.AddCrossRoom(pair, previous, item);
            }
        }
        user.RecentByRoom[item.RoomId] = item;
        recentEvents.Enqueue(item);
    }

    internal OperationsAnalyticsUserArtifact AddUser(OperationsAnalyticsUserArtifact artifact)
    {
        var detail = artifact.Detail;
        users.Remove(detail.Uid, out var user);
        var activity = user?.Build(completeThrough, revisitDays) ?? new();
        var userSamples = user?.BuildSamples() ?? [];

        Increment(activeDays, activity.ActiveDays);
        Increment(activeSessions, activity.ActiveSessions);
        eligibleUsers += activity.RevisitEligible ? 1 : 0;
        returningUsers += activity.Returned ? 1 : 0;
        if (user is not null)
        {
            foreach (var pair in user.RoomPairs)
            {
                Increment(roomPairs, pair);
            }
            for (var band = 0; band < continuousSegments.Length; band++)
            {
                var count = user.ContinuousBuckets[band];
                continuousSegments[band] += count;
                continuousUsers[band] += count > 0 ? 1 : 0;
            }
        }
        foreach (var room in detail.Rooms)
        {
            var frequency = user?.RoomFrequency(room.RoomId);
            var cohorts = roomCohorts[room.RoomId];
            (detail.Rooms.Length == 1 ? cohorts.Single : cohorts.Multi).Add(frequency, completeThrough, revisitDays);
            if (frequency is { ActiveDays: > 0 })
            {
                Increment(speakingUsersByRoom, room.RoomId);
            }
        }
        foreach (var sample in userSamples)
        {
            samples.Add(sample);
        }

        var stickinessBand = activity.ActiveDays switch
        {
            0 => 0,
            1 => 1,
            < 4 => 2,
            < 8 => 3,
            _ => 4
        };
        stickinessPayments[stickinessBand].Add(detail.Metrics);
        var crossRoomBand = user?.SpeakingRooms switch
        {
            null or 0 => 0,
            1 => 1,
            _ => activity.HasShortRoomOverlap ? 3 : 2
        };
        crossRoomPayments[crossRoomBand].Add(detail.Metrics);
        return artifact with { Detail = detail with { Activity = activity }, ActivitySamples = userSamples };
    }

    internal OperationsAnalyticsActivityInsights Build()
    {
        var starts = OperationsAnalyticsActivityUserAccumulator.ContinuousBandStarts;
        return new()
        {
            ActiveDays = Distribution(activeDays),
            ActiveSessions = Distribution(activeSessions),
            Revisit = new(eligibleUsers, returningUsers),
            CrossRoomOverlaps = roomPairs.OrderBy(pair => roomOrder[pair.Key.RoomId])
                .ThenBy(pair => roomOrder[pair.Key.OtherRoomId])
                .Select(pair => new OperationsAnalyticsOverlap
                {
                    RoomId = pair.Key.RoomId, OtherRoomId = pair.Key.OtherRoomId, Users = pair.Value
                }).ToArray(),
            Rooms = roomCohorts.OrderBy(entry => roomOrder[entry.Key]).Select(entry =>
                new OperationsAnalyticsRoomActivity(entry.Key, speakingUsersByRoom.GetValueOrDefault(entry.Key),
                    entry.Value.Single.Build(), entry.Value.Multi.Build())).ToArray(),
            Continuous = Enumerable.Range(0, starts.Count).Select(band =>
                new OperationsAnalyticsContinuousBucket(starts[band], band + 1 < starts.Count ? starts[band + 1] : null,
                    continuousSegments[band], continuousUsers[band])).ToArray(),
            StickinessPayments = stickinessPayments.Select(group => group.Build()).ToArray(),
            CrossRoomPayments = crossRoomPayments.Select(group => group.Build()).ToArray()
        };
    }

    internal OperationsAnalyticsActivitySample[] BuildSamples() => samples.Build();

    private OperationsAnalyticsActivityUserAccumulator GetUser(string uid)
    {
        if (!users.TryGetValue(uid, out var user))
        {
            user = new();
            users.Add(uid, user);
        }
        return user;
    }

    private static OperationsAnalyticsDistribution[] Distribution(Dictionary<int, long> counts) =>
        counts.OrderBy(entry => entry.Key)
            .Select(entry => new OperationsAnalyticsDistribution { Count = entry.Key, Users = entry.Value }).ToArray();

    private static void Increment<TKey>(Dictionary<TKey, long> counts, TKey key) where TKey : notnull =>
        counts[key] = counts.GetValueOrDefault(key) + 1;
}
