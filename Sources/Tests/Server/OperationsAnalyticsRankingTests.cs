using System.Globalization;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>验证报表整体排行、房间筛选及分位数口径。</summary>
public sealed class OperationsAnalyticsRankingTests
{
    [Fact]
    public void UsesNearestRankAndDifferentPercentilePopulations()
    {
        var users = Enumerable.Range(1, 20).Select(i => new OperationsAnalyticsRankingItem
        {
            Uid = i.ToString(CultureInfo.InvariantCulture),
            ObservedAmount = i > 10 ? i : 0,
            InteractionCount = i,
            Rooms = Enumerable.Range(1, i <= 5 ? 1 : i <= 14 ? 2 : 3)
                .Select(room => new OperationsAnalyticsRankingRoom(room.ToString(CultureInfo.InvariantCulture), 1, 0)).ToArray()
        }).ToArray();

        var rankings = new OperationsAnalyticsRankings(users, CancellationToken.None);
        var page = rankings.ReadPage(new() { MaxRank = 1 }, CancellationToken.None);

        Assert.Single(page.Items);
        Assert.Equal(new OperationsAnalyticsRankPercentiles[]
        {
            new("Revenue", 10, 20, 18, 15, 13),
            new("Interactions", 20, 19, 15, 10, 6),
            new("Rooms", 20, 3, 3, 2, 2)
        }, page.Percentiles);
    }

    [Fact]
    public void KeepsGlobalRankAcrossThresholdsAndLargeUidTies()
    {
        var users = new OperationsAnalyticsRankingItem[]
        {
            CreateUser("9007199254740995", 60, 10, "1", "2"),
            CreateUser("99", 80, 1, "1"),
            CreateUser("100", 10, 18, "2"),
            CreateUser("9007199254740993", 60, 7, "2")
        };
        var rankings = new OperationsAnalyticsRankings(users, CancellationToken.None);
        var filter = new OperationsAnalyticsRankingQuery
        {
            MaxRank = 3, MinRevenue = 50, MinRevenueShare = 0.2m, MinInteractions = 5, RoomId = "2"
        };

        var page = rankings.ReadPage(filter, CancellationToken.None);

        Assert.Equal(2, page.Total);
        Assert.Collection(page.Items,
            first =>
            {
                Assert.Equal("9007199254740993", first.Uid);
                Assert.Equal(2, first.Rank);
                Assert.Equal(0.2m, first.RevenueShare);
                Assert.Equal(new OperationsAnalyticsRankingRoom("2", 7, 60), Assert.Single(first.Rooms));
            },
            second =>
            {
                Assert.Equal("9007199254740995", second.Uid);
                Assert.Equal(3, second.Rank);
                Assert.Equal(2, second.RoomCount);
                Assert.Equal(new[] { "1", "2" }, second.Rooms.Select(room => room.RoomId));
            });
        Assert.Empty(rankings.ReadPage(filter with { MinRevenueShare = 0.21m }, CancellationToken.None).Items);
    }

    [Fact]
    public void PagesZeroRevenueUsersAndDoesNotInventRevenuePercentiles()
    {
        var users = Enumerable.Range(1, 61).Reverse().Select(i => OperationsAnalyticsRankings.ProjectUser(new()
        {
            Uid = i.ToString(CultureInfo.InvariantCulture),
            Metrics = new() { DanmuCount = 1 },
            Rooms = [new() { RoomId = "1", Metrics = new() { DanmuCount = 1 } }]
        }, 0)).ToArray();
        var rankings = new OperationsAnalyticsRankings(users, CancellationToken.None);

        var page = rankings.ReadPage(new() { Page = 2 }, CancellationToken.None);

        Assert.Equal(61, page.Total);
        Assert.Equal(11, page.Items.Length);
        Assert.Equal("51", page.Items[0].Uid);
        Assert.Equal(51, page.Items[0].Rank);
        Assert.All(page.Items, user => Assert.Null(user.RevenueShare));
        Assert.Equal(new("Revenue", 0, null, null, null, null), page.Percentiles[0]);
        Assert.Empty(rankings.ReadPage(new() { Page = int.MaxValue }, CancellationToken.None).Items);
        Assert.Empty(rankings.ReadPage(new() { MinRevenueShare = 0.01m }, CancellationToken.None).Items);
    }

    [Theory]
    [InlineData("Revenue", "1")]
    [InlineData("Interactions", "2")]
    [InlineData("Rooms", "3")]
    [InlineData("SuperChat", "2")]
    [InlineData("Gifts", "3")]
    [InlineData("Guard", "1")]
    public void AppliesTheSelectedRankingDimension(string ranking, string firstUid)
    {
        var rankings = new OperationsAnalyticsRankings(new[]
        {
            CreateUser("1", 100, 4, "1") with { GuardAmount = 80, GiftAmount = 20 },
            CreateUser("2", 50, 6, "1") with { SuperChatAmount = 50 },
            CreateUser("3", 40, 5, "1", "2") with { GiftAmount = 40 }
        }, CancellationToken.None);

        var page = rankings.ReadPage(new() { RankBy = ranking, MaxRank = 1 }, CancellationToken.None);

        Assert.Equal(firstUid, Assert.Single(page.Items).Uid);
    }

    private static OperationsAnalyticsRankingItem CreateUser(string uid, decimal revenue, long interactions, params string[] rooms) =>
        OperationsAnalyticsRankings.ProjectUser(new()
        {
            Uid = uid,
            Metrics = new() { ObservedAmount = revenue, DanmuCount = interactions },
            Rooms = rooms.Select((id, index) => new OperationsAnalyticsUserRoom
            {
                RoomId = id,
                Metrics = new() { ObservedAmount = index == 0 ? revenue : 0, DanmuCount = index == 0 ? interactions - rooms.Length + 1 : 1 }
            }).ToArray()
        }, 300);
}
