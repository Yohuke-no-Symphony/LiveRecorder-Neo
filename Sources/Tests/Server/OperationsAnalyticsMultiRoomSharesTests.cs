using System.Globalization;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Tests;

public sealed class OperationsAnalyticsMultiRoomSharesTests
{
    [Fact]
    public void UsesEveryRequiredRoomAndUserTotalsAcrossTheReport()
    {
        var users = new[]
        {
            User("1", ("7", 2, 5), ("11", 2, 5), ("22", 6, 20)),
            User("2", ("7", 6, 0), ("11", 6, 20)),
            User("3", ("7", 7, 200), ("22", 7, 300)),
            User("4", ("7", 10, 25), ("11", 10, 25), ("22", 10, 25), ("33", 10, 25)),
            User("5", ("7", 5, 5), ("11", 5, 10)),
            User("6", ("7", 4, 10), ("11", 5, 15)),
            User("7", ("7", 100, 1_000)),
        };
        var rankings = new OperationsAnalyticsRankings(users, CancellationToken.None);
        var query = new OperationsAnalyticsMultiRoomSharesQuery
        {
            RequiredRoomIds = ["7", "11"], MinRooms = 2, MaxRooms = 3, MinRevenue = 20, MinInteractions = 10
        };

        var response = rankings.ReadMultiRoomShares(query, ["7", "11", "22", "33"], CancellationToken.None);

        Assert.Equal(2L, response.MatchingUsers);
        Assert.Equal(50m, response.ObservedAmount);
        Assert.Equal(new OperationsAnalyticsMultiRoomShare[]
        {
            new("7", 2, 1m, 5m, 0.1m), new("11", 2, 1m, 25m, 0.5m),
            new("22", 1, 0.5m, 20m, 0.4m), new("33", 0, 0m, 0m, 0m)
        }, response.Rooms);
    }

    [Fact]
    public void CountsBeyondTheRankingPageAndDistinguishesEmptyAndUnpaidCohorts()
    {
        var users = Enumerable.Range(1, 51)
            .Select(index => User(index.ToString(CultureInfo.InvariantCulture), ("7", 1, 0), ("11", 1, 0)))
            .Append(User("99", ("7", 20, 25))).ToArray();
        var rankings = new OperationsAnalyticsRankings(users, CancellationToken.None);

        var unpaid = rankings.ReadMultiRoomShares(new(), ["7", "11", "22"], CancellationToken.None);
        var empty = rankings.ReadMultiRoomShares(new() { MinRooms = 3 }, ["7", "11", "22"], CancellationToken.None);

        Assert.Equal(51L, unpaid.MatchingUsers);
        Assert.Equal(0m, unpaid.ObservedAmount);
        Assert.Equal(new OperationsAnalyticsMultiRoomShare[]
        {
            new("7", 51, 1m, 0m, null), new("11", 51, 1m, 0m, null), new("22", 0, 0m, 0m, null)
        }, unpaid.Rooms);
        Assert.Equal(0L, empty.MatchingUsers);
        Assert.Equal(0m, empty.ObservedAmount);
        Assert.Equal(3, empty.Rooms.Length);
        Assert.All(empty.Rooms, room =>
        {
            Assert.Equal(0L, room.Users);
            Assert.Null(room.UserShare);
            Assert.Null(room.RevenueShare);
        });
    }

    private static OperationsAnalyticsRankingItem User(string uid, params (string Room, long Interactions, decimal Revenue)[] rooms) =>
        OperationsAnalyticsRankings.ProjectUser(new()
        {
            Uid = uid,
            Metrics = new() { DanmuCount = rooms.Sum(room => room.Interactions), ObservedAmount = rooms.Sum(room => room.Revenue) },
            Rooms = rooms.Select(room => new OperationsAnalyticsUserRoom
            {
                RoomId = room.Room, Metrics = new() { DanmuCount = room.Interactions, ObservedAmount = room.Revenue }
            }).ToArray()
        }, 3_000m);
}
