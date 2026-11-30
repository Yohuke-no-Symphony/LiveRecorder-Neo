using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsAudienceAggregation(
    IReadOnlyDictionary<string, long> roomOrder,
    IReadOnlyDictionary<string, OperationsAnalyticsMetrics> roomTotals,
    IReadOnlyDictionary<string, string> streamerIds)
{
    private readonly Dictionary<string, (string[] RoomIds, long Users, decimal ObservedAmount)> combinations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> exclusiveByRoom = new(StringComparer.Ordinal);
    private readonly Dictionary<int, long> roomDistribution = [];
    private readonly Dictionary<int, long> streamerDistribution = [];
    private readonly Dictionary<(string RoomId, string OtherRoomId), long> overlaps = [];
    private readonly Dictionary<(string FirstRoomId, string? RevenueRoomId), long> firstFlows = [];

    internal long ExclusiveUsers { get; private set; }
    internal long PayingUsers { get; private set; }

    internal void Add(OperationsAnalyticsUserDetail user)
    {
        var rooms = user.Rooms;
        var roomIds = rooms.Select(room => room.RoomId).ToArray();
        Increment(roomDistribution, rooms.Length);
        Increment(streamerDistribution, roomIds.Select(roomId => streamerIds[roomId]).Distinct(StringComparer.Ordinal).Count());
        if (roomIds.Length == 1)
        {
            ExclusiveUsers++;
            Increment(exclusiveByRoom, roomIds[0]);
        }
        if (user.Metrics.PayingUsers > 0)
        {
            PayingUsers++;
        }

        for (var left = 0; left < rooms.Length; left++)
        {
            var room = rooms[left];
            roomTotals[room.RoomId].InteractionUsers++;
            roomTotals[room.RoomId].PayingUsers += room.Metrics.PayingUsers;
            for (var right = left + 1; right < rooms.Length; right++)
            {
                Increment(overlaps, (room.RoomId, rooms[right].RoomId));
            }
        }

        var key = string.Join(',', roomIds);
        var previous = combinations.GetValueOrDefault(key);
        combinations[key] = (previous.RoomIds ?? roomIds, previous.Users + 1, previous.ObservedAmount + user.Metrics.ObservedAmount);

        var firstRoom = rooms.MinBy(room => room.FirstInteractionAtUtc ?? DateTime.MaxValue)!;
        var revenueRoom = rooms.Where(room => room.FirstRevenueAtUtc.HasValue).MinBy(room => room.FirstRevenueAtUtc);
        Increment(firstFlows, (firstRoom.RoomId, revenueRoom?.RoomId));
    }

    internal OperationsAnalyticsCombination[] BuildCombinations() => combinations
        .OrderByDescending(group => group.Value.Users).ThenBy(group => group.Key, StringComparer.Ordinal)
        .Select(group => new OperationsAnalyticsCombination
        {
            RoomIds = group.Value.RoomIds,
            Users = group.Value.Users,
            ObservedAmount = group.Value.ObservedAmount
        }).ToArray();

    internal OperationsAnalyticsReportRoom[] BuildRooms() => roomTotals.OrderBy(room => roomOrder[room.Key])
        .Select(room => new OperationsAnalyticsReportRoom
        {
            RoomId = room.Key,
            Metrics = room.Value,
            ExclusiveUsers = exclusiveByRoom.GetValueOrDefault(room.Key)
        }).ToArray();

    internal OperationsAnalyticsOverlap[] BuildOverlaps() => overlaps.OrderBy(pair => roomOrder[pair.Key.RoomId])
        .ThenBy(pair => roomOrder[pair.Key.OtherRoomId])
        .Select(pair => new OperationsAnalyticsOverlap { RoomId = pair.Key.RoomId, OtherRoomId = pair.Key.OtherRoomId, Users = pair.Value })
        .ToArray();

    internal OperationsAnalyticsDistribution[] BuildRoomDistribution() => BuildDistribution(roomDistribution);

    internal OperationsAnalyticsDistribution[] BuildStreamerDistribution() => BuildDistribution(streamerDistribution);

    internal OperationsAnalyticsFirstFlow[] BuildFirstFlows() => firstFlows.OrderBy(flow => roomOrder[flow.Key.FirstRoomId])
        .ThenBy(flow => flow.Key.RevenueRoomId is { } roomId ? roomOrder[roomId] : long.MaxValue)
        .Select(flow => new OperationsAnalyticsFirstFlow
        {
            FirstRoomId = flow.Key.FirstRoomId,
            RevenueRoomId = flow.Key.RevenueRoomId,
            Users = flow.Value
        }).ToArray();

    private static OperationsAnalyticsDistribution[] BuildDistribution(Dictionary<int, long> distribution) => distribution
        .OrderBy(entry => entry.Key).Select(entry => new OperationsAnalyticsDistribution { Count = entry.Key, Users = entry.Value }).ToArray();

    private static void Increment<TKey>(Dictionary<TKey, long> counts, TKey key) where TKey : notnull =>
        counts[key] = counts.GetValueOrDefault(key) + 1;
}
