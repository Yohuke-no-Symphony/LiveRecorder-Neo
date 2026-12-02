using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证账号私有历史的日期、状态、身份查询和候选分页。</summary>
public sealed class OperationsAnalyticsHistoryFiltersHttpTests
{
    private const string REPORTS = "/api/operations-analytics/reports";

    /// <summary>对完整落入运营日的报表组合筛选，并在计数和分页之前区分完整与部分完成。</summary>
    [MongoHttpFact]
    public async Task FiltersCompleteOperatingDayRangesAndPublishedStatesBeforePaging()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var owner = await LoginAsync(fixture);
        var jobs = fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var start = new DateOnly(2026, 11, 10);
        var end = start.AddDays(2);
        var scope = new OperationsAnalyticsQuery { RoomIds = ["123"], StartDate = start, EndDate = end };
        var matching = Enumerable.Range(0, 25).Select(i => Report(owner, scope with
        {
            RoomIds = i % 2 == 0 ? ["123", "789"] : ["456"],
            StartDate = i == 1 ? end : start, EndDate = i == 0 ? start : end
        }, i)).ToArray();
        OperationsAnalyticsCoverage[] gaps =
        [
            new() { MissingSessions = 1 }, new() { FailedSessions = 1 },
            new() { MissingSourceCount = 1 }, new() { CoverageGaps = 1 }
        ];
        var partial = gaps.Select((coverage, i) =>
        {
            var job = Report(owner, scope, i + 30);
            job.ReportCoverage = coverage;
            return job;
        }).ToArray();
        await jobs.InsertManyAsync([
            .. matching, .. partial, Report("other-account", scope, 40), Report(owner, scope, 41, "Deleted"),
            Report(owner, scope with { StartDate = start.AddDays(-1) }, 42),
            Report(owner, scope with { EndDate = end.AddDays(1) }, 43),
            Report(owner, scope with { RoomIds = ["999"] }, 44),
            Report(owner, scope with { Uid = "42" }, 45), Report(owner, scope, 46, "Queued"), Report(owner, scope, 47, "Running"),
            Report(owner, scope, 48, "Stale"), Report(owner, scope, 49, "Failed"), Report(owner, scope, 50, "Empty")
        ]);
        await jobs.UpdateOneAsync(job => job.Id == matching[0].Id, Builders<OperationsAnalyticsJob>.Update.Unset(job => job.ReportCoverage));

        const string PERIOD = "?type=room&roomIds=123&roomIds=456&startDate=2026-11-10&endDate=2026-11-12";
        var first = await Read(PERIOD + "&status=Completed");
        var second = await Read(PERIOD + "&status=Completed&page=2");
        Assert.Equal(25, first.Total);
        Assert.Equal(first.Total, second.Total);
        Assert.Equal(24, first.Items.Count);
        Assert.Equal(matching.Reverse().Select(job => job.Id), first.Items.Concat(second.Items).Select(item => item.Id));
        Assert.All(first.Items.Concat(second.Items), item => Assert.Equal("Completed", item.Status));
        var incomplete = await Read(PERIOD + "&status=Partial");
        Assert.Equal(partial.Reverse().Select(job => job.Id), incomplete.Items.Select(item => item.Id));
        Assert.All(incomplete.Items, item => Assert.Equal("Partial", item.Status));
        Assert.Equal(new[] { "Running", "Queued" }, (await Read(PERIOD + "&status=InProgress")).Items.Select(item => item.Status));
        foreach (var status in new[] { "Stale", "Failed", "Empty" })
        {
            Assert.Equal(status, Assert.Single((await Read(PERIOD + "&status=" + status)).Items).Status);
        }
        Assert.Equal(matching[0].Id, Assert.Single((await Read("?type=room&roomIds=123&endDate=2026-11-10")).Items).Id);
        Assert.Equal(matching[1].Id, Assert.Single((await Read("?type=room&roomIds=456&startDate=2026-11-12")).Items).Id);
        foreach (var invalid in new[] { "?startDate=2026-11-12&endDate=2026-11-10", "?status=Unknown", "?uids=abc", "?page=0" })
        {
            using var rejected = await fixture.Admin.Client.GetAsync(REPORTS + invalid);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        async Task<OperationsAnalyticsHistoryPage> Read(string suffix) =>
            (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS + suffix))!;
    }

    /// <summary>跨页查询身份，按昵称展示命中的曾用名，按完整 ID 展示最近有名的身份。</summary>
    [MongoHttpFact]
    public async Task SearchesPrivateRoomAndUserAliasesAndPaginatesDistinctIds()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var owner = await LoginAsync(fixture);
        var jobs = fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var day = new DateOnly(2026, 11, 10);
        var scope = new OperationsAnalyticsQuery { RoomIds = ["123"], StartDate = day, EndDate = day };
        const string UID = "9223372036854775807";
        var renamed = scope with { Uid = UID };
        var old = Report(owner, renamed, 1, userName: "Old.[Alias]");
        var recent = Report(owner, renamed, 30, userName: "同名");
        var unnamed = Report(owner, renamed, 32, "Empty");
        var namesake = Report(owner, scope with { Uid = "42" }, 31, userName: "同名");
        var unknown = Report(owner, scope with { Uid = "420" }, 33, "Empty");
        var others = Enumerable.Range(1000, 25).Select(number => Report(owner, scope with
        {
            Uid = number.ToString(CultureInfo.InvariantCulture)
        }, number, userName: "观众")).ToArray();
        var oldRoom = Report(owner, scope with { RoomIds = ["123", "456", "789"] }, 1, "Empty");
        oldRoom.ReportRooms = [new() { Id = "123", Name = "老电台" }, new() { Id = "456", Name = "隔壁" }];
        var newRoom = Report(owner, scope, 2, "Empty");
        newRoom.ReportRooms = [new() { Id = "123", Name = "月光电台", AvatarUrl = "/api/streamers/moon/avatar" }];
        await jobs.InsertManyAsync([
            old, recent, unnamed, namesake, unknown, .. others, oldRoom, newRoom,
            Report("other-account", scope with { Uid = "9001" }, 38, userName: "私有"),
            Report(owner, scope with { Uid = "9002" }, 39, "Deleted", "私有")
        ]);

        var alias = Assert.Single((await Options("user", "old.[ali")).Items);
        Assert.Equal(new OperationsAnalyticsHistoryFilterOption(UID, "Old.[Alias]", "/api/audience/" + UID + "/avatar"), alias);
        Assert.Equal("同名", Assert.Single((await Options("user", UID)).Items).Name);
        Assert.Equal(new[] { "42", UID }, (await Options("user", "同名")).Items.Select(option => option.Id));
        Assert.Empty((await Options("user", ".*")).Items);
        Assert.Empty((await Options("user", "私有")).Items);
        Assert.Equal("42", Assert.Single((await Options("user", "42")).Items).Id);
        Assert.Null(Assert.Single((await Options("user", "420")).Items).Name);
        var page1 = await Options("user", "", 1);
        var page2 = await Options("user", "", 2);
        Assert.True(page1.HasMore);
        Assert.False(page2.HasMore);
        Assert.Equal(2, page2.Page);
        Assert.Equal(28, page1.Items.Concat(page2.Items).Select(option => option.Id).Distinct().Count());
        Assert.Equal(28, page1.Items.Count + page2.Items.Count);

        var oldHost = Assert.Single((await Options("room", "老电")).Items);
        Assert.Equal(new OperationsAnalyticsHistoryFilterOption("123", "老电台", null), oldHost);
        Assert.Equal(new OperationsAnalyticsHistoryFilterOption("123", "月光电台", "/api/streamers/moon/avatar"),
            Assert.Single((await Options("room", "123")).Items));
        Assert.Equal("456", Assert.Single((await Options("room", "隔壁")).Items).Id);
        Assert.Null(Assert.Single((await Options("room", "789")).Items).Name);
        var selected = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(
            REPORTS + "?type=user&uids=" + UID + "&uids=42&uids=42"))!;
        Assert.Equal(new[] { unnamed.Id, namesake.Id, recent.Id, old.Id }, selected.Items.Select(item => item.Id));
        using var guest = fixture.NewBrowser();
        using var denied = await guest.Client.GetAsync(REPORTS + "/filter-options?type=user");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var invalid = await fixture.Admin.Client.GetAsync(REPORTS + "/filter-options?type=other");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        async Task<OperationsAnalyticsHistoryFilterOptionsPage> Options(string type, string search, int page = 1) =>
            (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsHistoryFilterOptionsPage>(
                $"{REPORTS}/filter-options?type={type}&q={Uri.EscapeDataString(search)}&page={page}"))!;
    }

    private static async Task<string> LoginAsync(HttpServerFixture fixture)
    {
        await fixture.InstallAsync();
        var profile = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        return profile["user"]!["id"]!.GetValue<string>();
    }

    private static OperationsAnalyticsJob Report(string owner, OperationsAnalyticsQuery scope, int minute,
        string state = "Completed", string? userName = null) => new()
    {
        OwnerId = owner, Kind = OperationsAnalyticsAssignment.BUILD_REPORT, ReportQuery = scope, State = state, ReportUserName = userName,
        CreatedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(minute)
    };
}
