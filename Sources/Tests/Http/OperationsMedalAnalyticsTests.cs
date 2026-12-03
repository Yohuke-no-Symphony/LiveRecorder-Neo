using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>核对粉丝牌观众与主播口径、报告权限和历史观测截止。</summary>
public sealed class OperationsMedalAnalyticsTests
{
    private static readonly DateTime End = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GroupsOneViewerPerStreamerAndAttributesRoomPaymentsOnlyOnce()
    {
        var aggregate = new OperationsMedalAggregation(End, 7, new Dictionary<string, string>
        {
            ["1"] = "100", ["2"] = "100", ["3"] = "200", ["4"] = "room:4"
        }, new HashSet<string> { "300" });
        aggregate.Add(User("9", new("1", 2, 0), new("2", 3, 10), new("3", 1, 100)),
            Wall("9", "Complete", End.AddDays(-8), Badge("100", 25), Badge("200", 5),
                Badge("300", 41), Badge("300", 42), Badge("400", 8)));
        aggregate.Add(User("10", new OperationsAnalyticsRankingRoom("3", 2, 0)),
            Wall("10", "WornOnly", End.AddDays(-1), Badge("100", 21)));
        aggregate.Add(User("11", new("1", 2, 0), new("4", 1, 0)), Wall("11", "Complete", End));
        aggregate.Add(User("12", new OperationsAnalyticsRankingRoom("1", 1, 0)), Wall("12", "Hidden", End));
        aggregate.Add(User("13", new OperationsAnalyticsRankingRoom("1", 1, 0)), Wall("13", "Complete", End.AddDays(1), Badge("100", 31)));

        var report = aggregate.Build();

        Assert.Equal(5, report.TotalUsers);
        Assert.Equal(3, report.CoveredUsers);
        Assert.Equal(1, report.StaleUsers);
        Assert.Equal(End.AddDays(-8), report.FirstObservedAtUtc);
        Assert.Equal(End, report.LastObservedAtUtc);
        var streamer = Assert.Single(report.Streamers, row => row.StreamerUid == "100");
        Assert.Equal("Report", streamer.Scope);
        Assert.Equal(2m / 3m, streamer.Share);
        Assert.Equal(new OperationsMedalLevelCount(21, 2), Assert.Single(streamer.Levels));
        Assert.Equal("Archived", Assert.Single(report.Streamers, row => row.StreamerUid == "300").Scope);
        Assert.Equal("Unmatched", Assert.Single(report.Streamers, row => row.StreamerUid == "400").Scope);
        Assert.Equal(new OperationsMedalLevelGroup("Level", 21, 1, 1, 10, 5),
            Assert.Single(report.StreamerLevels, row => row.FromLevel == 21));
        Assert.Equal(new OperationsMedalLevelGroup("Level", 1, 1, 1, 100, 1),
            Assert.Single(report.StreamerLevels, row => row.FromLevel == 1));
        Assert.Equal(4, Assert.Single(report.StreamerLevels, row => row.Kind == "Unknown").Samples);
        Assert.Equal(1, Assert.Single(report.StreamerLevels, row => row.Kind == "NoMedal").Samples);
        Assert.Equal(new OperationsMedalLevelGroup("Level", 41, 1, 1, 110, 6),
            Assert.Single(report.HighestLevels, row => row.FromLevel == 41));
        Assert.Equal(110m, report.StreamerLevels.Sum(row => row.ObservedAmount));
        Assert.Equal(110m, report.HighestLevels.Sum(row => row.ObservedAmount));
        Assert.Equal(5, report.HighestLevels.Sum(row => row.Samples));
    }

    [Fact]
    public void CutsOffAtReportCreationOrJustBeforeTheOperatingRangeEnds()
    {
        var query = new OperationsAnalyticsQuery
        {
            StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 31),
            Parameters = new() { OperatingDayStartMinute = 240 }
        };
        var report = new OperationsAnalyticsReport { Query = query, TimeZone = "UTC" };
        var job = new OperationsAnalyticsJob { CreatedAtUtc = End.AddHours(1) };
        Assert.Equal(job.CreatedAtUtc, OperationsMedalAnalyticsService.Cutoff(job, report));
        job.CreatedAtUtc = End.AddDays(5);
        Assert.Equal(End.AddHours(4).AddMilliseconds(-1), OperationsMedalAnalyticsService.Cutoff(job, report));
    }

    [MongoHttpFact]
    public async Task ReadsAndFreezesOnlyOwnedReportShardsAndHistoricalObservations()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var owner = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var cutoff = End.AddMilliseconds(-1);
        var job = new OperationsAnalyticsJob
        {
            OwnerId = owner["user"]!["id"]!.GetValue<string>(), Kind = OperationsAnalyticsAssignment.BUILD_REPORT,
            State = "Completed", CreatedAtUtc = End.AddDays(2), Fingerprint = "medals-v1",
            ReportQuery = new() { StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 31), RoomIds = ["123"] },
            ReportRooms = [new() { Id = "123", StreamerId = "100" }], ReportTimeZone = "UTC",
            MedalContext = new(1, ["300"])
        };
        await OperationsAnalyticsHistoryHttpTests.WriteSnapshotAsync(fixture, job);
        await fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).InsertOneAsync(job);
        var observations = fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        await observations.InsertManyAsync([Wall("42", "Complete", cutoff.AddDays(-2), Badge("100", 20)),
            Wall("42", "Complete", End, Badge("100", 45)), Wall("42", "Failed", cutoff)]);
        var path = $"/api/operations-analytics/reports/{job.Id}/medals?snapshot=true";
        var report = (await fixture.Admin.Client.GetFromJsonAsync<OperationsMedalInsights>(path))!;
        Assert.Equal(cutoff, report.AsOfUtc);
        Assert.Equal(1, report.CoveredUsers);
        Assert.Equal(1, report.StaleUsers);
        Assert.Equal(11, Assert.Single(report.HighestLevels).FromLevel);
        Assert.Equal(35, Assert.Single(report.StreamerLevels).ObservedAmount);

        await observations.InsertOneAsync(Wall("42", "Complete", cutoff.AddMilliseconds(-1), Badge("100", 39)));
        var reopened = (await fixture.Admin.Client.GetFromJsonAsync<OperationsMedalInsights>(path))!;
        Assert.Equal(report.HighestLevels, reopened.HighestLevels);
        Assert.Equal(report.FirstObservedAtUtc, reopened.FirstObservedAtUtc);

        await fixture.Context.Collection<AudienceMedalJob>("audience_medal_jobs").InsertOneAsync(new()
        {
            Kind = "Report", State = "Completed", WorkerId = "analysis-1", ExecutingWorkerId = "analysis-1",
            ReportId = job.Id, OwnerId = job.OwnerId, AccountId = "bound-account", LastProcessedItemId = "internal-item"
        });
        var progress = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>(
            $"/api/operations-analytics/reports/{job.Id}/medals/sync?snapshot=true");
        Assert.Equal("analysis-1", progress!["executingWorkerId"]!.GetValue<string>());
        Assert.False(progress.ContainsKey("accountId"));
        Assert.False(progress.ContainsKey("ownerId"));
        Assert.False(progress.ContainsKey("lastProcessedItemId"));

        var outsider = await fixture.CreateUserAsync("other-medal-reader@example.test");
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{outsider.Id}/permissions",
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS });
        grant.EnsureSuccessStatusCode();
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(outsider.Email, HttpServerFixture.USER_PASSWORD);
        using var denied = await browser.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    private static AudienceMedalBadge Badge(string streamer, int level) => new(streamer, streamer, "牌", level, false);

    private static AudienceMedalSnapshot Wall(string uid, string status, DateTime date, params AudienceMedalBadge[] badges) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Uid = uid, Status = status, ObservedAtUtc = date, Medals = badges
    };

    private static OperationsAnalyticsRankingItem User(string uid, params OperationsAnalyticsRankingRoom[] rooms) => new()
    {
        Uid = uid, Rooms = rooms, InteractionCount = rooms.Sum(room => room.InteractionCount), ObservedAmount = rooms.Sum(room => room.ObservedAmount)
    };
}
