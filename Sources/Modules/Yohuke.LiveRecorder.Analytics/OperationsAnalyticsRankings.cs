using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsRankings
{
    private const int PAGE_SIZE = 50;

    private static readonly IReadOnlyDictionary<string, Func<OperationsAnalyticsRankingItem, decimal>> Values =
        new Dictionary<string, Func<OperationsAnalyticsRankingItem, decimal>>(StringComparer.Ordinal)
        {
            [OperationsAnalyticsRankingQuery.REVENUE] = user => user.ObservedAmount,
            [OperationsAnalyticsRankingQuery.INTERACTIONS] = user => user.InteractionCount,
            [OperationsAnalyticsRankingQuery.ROOMS] = user => user.RoomCount,
            [OperationsAnalyticsRankingQuery.SUPER_CHAT] = user => user.SuperChatAmount,
            [OperationsAnalyticsRankingQuery.GIFTS] = user => user.GiftAmount,
            [OperationsAnalyticsRankingQuery.GUARD] = user => user.GuardAmount
        };

    private static readonly (string Method, Func<OperationsAnalyticsRankingItem, decimal> Amount)[] PaymentCategories =
    [
        ("SuperChat", user => user.SuperChatAmount),
        ("Gift", user => user.GiftAmount),
        ("Guard", user => user.GuardAmount)
    ];

    private readonly Dictionary<string, OperationsAnalyticsRankingItem[]> orders = new(StringComparer.Ordinal);
    private readonly OperationsAnalyticsRankPercentiles[] percentiles;
    private readonly OperationsAnalyticsValueInsights valueInsights;

    internal OperationsAnalyticsRankings(IReadOnlyCollection<OperationsAnalyticsRankingItem> users, CancellationToken cancellationToken,
        int payingRoomCountLimit = OperationsAnalyticsParameters.DEFAULT_PAYING_ROOM_COUNT_LIMIT)
    {
        foreach (var (metric, value) in Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            orders.Add(metric, users.OrderByDescending(value).ThenBy(user => user.Uid.Length)
                .ThenBy(user => user.Uid, StringComparer.Ordinal).ToArray());
        }

        var payingUsers = orders[OperationsAnalyticsRankingQuery.REVENUE].TakeWhile(user => user.ObservedAmount > 0).Count();
        percentiles =
        [
            CalculatePercentiles(OperationsAnalyticsRankingQuery.REVENUE, payingUsers),
            CalculatePercentiles(OperationsAnalyticsRankingQuery.INTERACTIONS, users.Count),
            CalculatePercentiles(OperationsAnalyticsRankingQuery.ROOMS, users.Count)
        ];
        valueInsights = CalculateValueInsights(users, payingRoomCountLimit, cancellationToken);
        EstimatedBytes = 2048L + 512L * users.Count + 160L * users.Sum(user => (long)user.RoomCount);
    }

    internal long EstimatedBytes { get; }

    internal static bool Supports(string rankBy) => Values.ContainsKey(rankBy);

    internal static OperationsAnalyticsRankingItem ProjectUser(OperationsAnalyticsUserDetail user, decimal reportRevenue) => new()
    {
        Uid = user.Uid,
        InteractionCount = Interactions(user.Metrics),
        ObservedAmount = user.Metrics.ObservedAmount,
        RevenueShare = reportRevenue > 0 ? user.Metrics.ObservedAmount / reportRevenue : null,
        SuperChatAmount = user.Metrics.SuperChatAmount,
        GiftAmount = user.Metrics.GiftAmount,
        GuardAmount = user.Metrics.GuardAmount,
        Rooms = user.Rooms.Select(room => new OperationsAnalyticsRankingRoom(room.RoomId, Interactions(room.Metrics),
            room.Metrics.ObservedAmount)).ToArray()
    };

    internal OperationsAnalyticsRankingPage ReadPage(OperationsAnalyticsRankingQuery query, CancellationToken cancellationToken)
    {
        var ordered = orders[query.RankBy];
        var lastRank = Math.Min(query.MaxRank ?? ordered.Length, ordered.Length);
        var skip = (query.Page - 1L) * PAGE_SIZE;
        var items = new List<OperationsAnalyticsRankingItem>(Math.Min(lastRank, PAGE_SIZE));
        var total = 0;
        for (var index = 0; index < lastRank; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var user = ordered[index];
            if (user.ObservedAmount < query.MinRevenue || (user.RevenueShare ?? 0) < query.MinRevenueShare ||
                user.InteractionCount < query.MinInteractions ||
                query.RoomId is { } roomId && !user.Rooms.Any(room => room.RoomId == roomId))
            {
                continue;
            }
            if (total >= skip && items.Count < PAGE_SIZE)
            {
                items.Add(user with { Rank = index + 1 });
            }
            total++;
        }
        return new(items.ToArray(), query.Page, PAGE_SIZE, total, percentiles) { ValueInsights = valueInsights };
    }

    internal OperationsAnalyticsMultiRoomShares ReadMultiRoomShares(OperationsAnalyticsMultiRoomSharesQuery query,
        IReadOnlyList<string> roomIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var required = query.RequiredRoomIds.ToHashSet(StringComparer.Ordinal);
        var roomTotals = roomIds.ToDictionary(id => id, _ => (Users: 0L, ObservedAmount: 0m), StringComparer.Ordinal);
        var minimumRooms = Math.Max(query.MinRooms, required.Count);
        var matchingUsers = 0L;
        var observedAmount = 0m;
        foreach (var user in orders[OperationsAnalyticsRankingQuery.ROOMS])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (user.RoomCount < minimumRooms)
            {
                break;
            }
            if (user.RoomCount > query.MaxRooms || user.ObservedAmount < query.MinRevenue ||
                user.InteractionCount < query.MinInteractions ||
                required.Count > 0 && user.Rooms.Count(room => required.Contains(room.RoomId)) != required.Count)
            {
                continue;
            }

            matchingUsers++;
            observedAmount += user.ObservedAmount;
            foreach (var room in user.Rooms)
            {
                var previous = roomTotals[room.RoomId];
                roomTotals[room.RoomId] = (previous.Users + 1, previous.ObservedAmount + room.ObservedAmount);
            }
        }

        var rooms = roomIds.Select(id =>
        {
            var room = roomTotals[id];
            return new OperationsAnalyticsMultiRoomShare(id, room.Users, matchingUsers > 0 ? (decimal)room.Users / matchingUsers : null,
                room.ObservedAmount, observedAmount > 0 ? room.ObservedAmount / observedAmount : null);
        }).ToArray();
        return new(matchingUsers, observedAmount, rooms);
    }

    private static long Interactions(OperationsAnalyticsMetrics metrics) =>
        checked(metrics.DanmuCount + metrics.GiftCount + metrics.SuperChatCount + metrics.GuardCount + metrics.RedPocketCount);

    private static OperationsAnalyticsValueInsights CalculateValueInsights(IReadOnlyCollection<OperationsAnalyticsRankingItem> users,
        int payingRoomCountLimit, CancellationToken cancellationToken)
    {
        var roomCounts = new Dictionary<(int InteractionRooms, int PayingRooms), long>();
        var paymentCounts = new long[1 << PaymentCategories.Length];
        foreach (var user in users)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (Math.Min(user.RoomCount, payingRoomCountLimit),
                Math.Min(user.Rooms.Count(room => room.ObservedAmount > 0), payingRoomCountLimit));
            roomCounts[key] = roomCounts.GetValueOrDefault(key) + 1;
            if (user.ObservedAmount <= 0)
            {
                continue;
            }

            var mask = 0;
            for (var index = 0; index < PaymentCategories.Length; index++)
            {
                if (PaymentCategories[index].Amount(user) > 0)
                {
                    mask |= 1 << index;
                }
            }
            paymentCounts[mask]++;
        }

        var roomFlows = roomCounts.OrderBy(entry => entry.Key.InteractionRooms).ThenBy(entry => entry.Key.PayingRooms)
            .Select(entry => new OperationsAnalyticsPayingRoomFlow(entry.Key.InteractionRooms, entry.Key.PayingRooms, entry.Value))
            .ToArray();
        var combinations = Enumerable.Range(1, paymentCounts.Length - 1)
            .Select(mask => new OperationsAnalyticsPaymentMethodCombination(PaymentCategories
                .Where((_, index) => (mask & (1 << index)) != 0).Select(category => category.Method).ToArray(), paymentCounts[mask]))
            .OrderBy(combination => combination.Methods.Length).ToArray();
        return new(roomFlows, combinations) { PayingRoomCountLimit = payingRoomCountLimit };
    }

    private OperationsAnalyticsRankPercentiles CalculatePercentiles(string metric, int sampleSize)
    {
        if (sampleSize == 0)
        {
            return new(metric, 0, null, null, null, null);
        }

        var sorted = orders[metric];
        var value = Values[metric];
        decimal At(int percentile)
        {
            var rank = (int)((sampleSize * (long)percentile + 99) / 100);
            return value(sorted[sampleSize - rank]);
        }

        return new(metric, sampleSize, At(95), At(75), At(50), At(30));
    }
}
