using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证主播总览的资料权限和统一的本地日期统计。</summary>
public sealed class StreamerArchiveOverviewHttpTests
{
    [MongoHttpFact]
    public async Task OverviewOmitsUnauthorizedSectionsAndReportsMissingDirectory()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);

        var streamer = new Streamer { Uid = 100, RoomId = 123 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var user = await fixture.CreateUserAsync("streamer-overview-reader@example.test");
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        var endpoint = $"/api/archives/streamers/{streamer.Id}/overview";

        async Task GrantAsync(params string[] permissions)
        {
            using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/permissions", permissions);
            grant.EnsureSuccessStatusCode();
        }

        await GrantAsync(PermissionIds.VIEW_RECORDINGS);
        using (var denied = await browser.Client.GetAsync(endpoint))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        await GrantAsync(PermissionIds.VIEW_ARCHIVE_SNAPSHOTS);
        using (var limited = await browser.Client.GetAsync(endpoint + "?timeZone=Asia%2FShanghai"))
        {
            limited.EnsureSuccessStatusCode();
            Assert.True(limited.Headers.CacheControl!.NoStore);
            Assert.False(limited.Headers.CacheControl.Public);
            var payload = (await limited.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.False(payload.ContainsKey("live"));
            Assert.Equal(7, payload["days"]!.GetValue<int>());
            var platform = payload["platform"]!;
            Assert.Null(platform["followers"]);
            Assert.Null(platform["medals"]);
            Assert.Null(platform["guards"]);
            Assert.Null(platform["videos"]!["publishedCount"]);
            Assert.False(platform["videos"]!["directoryComplete"]!.GetValue<bool>());
            Assert.All(platform["daily"]!.AsArray(), date => Assert.Null(date!["publishedVideos"]));
        }

        await GrantAsync(PermissionIds.VIEW_LIVE_ARCHIVES);
        var live = (await browser.Client.GetFromJsonAsync<JsonObject>(endpoint + "?days=30&timeZone=UTC"))!;
        Assert.False(live.ContainsKey("platform"));
        Assert.Equal(0, live["live"]!["sessionCount"]!.GetValue<long>());
        Assert.Equal(30, live["live"]!["daily"]!.AsArray().Count);
        var fullWindow = (await browser.Client.GetFromJsonAsync<StreamerArchiveOverview>(endpoint + "?days=90&timeZone=UTC"))!;
        Assert.Equal(90, fullWindow.Live!.Daily.Count);

        foreach (var query in new[] { "days=29", "days=91", "timeZone=Unknown%2FZone", "timeZone=Pacific%20Standard%20Time" })
        {
            using var invalid = await browser.Client.GetAsync(endpoint + "?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
    }

    [MongoHttpFact]
    public async Task LiveOverviewClipsToTheRangeAndUsesActualMinutesOnTheExtraDstHour()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var now = new DateTime(2026, 11, 2, 15, 0, 0, DateTimeKind.Utc);
        var streamer = new Streamer { Uid = 100, RoomId = 123 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);

        BroadcastSession Session(DateTime start, DateTime? end) => new()
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, StartedAtUtc = start, EndedAtUtc = end,
            MediaState = SessionMediaState.Purged, ArchiveState = SessionArchiveState.Available
        };

        var midnight = new DateTime(2026, 11, 1, 4, 0, 0, DateTimeKind.Utc);
        var first = new DateTime(2026, 10, 27, 4, 0, 0, DateTimeKind.Utc);
        var cross = Session(midnight.AddMinutes(-30), midnight.AddHours(25.5));
        var carry = Session(first.AddMinutes(-10), first.AddMinutes(20));
        var active = Session(now.AddMinutes(-30), null);
        var hidden = Session(midnight, midnight.AddHours(1));
        hidden.IsHidden = true;
        var removed = Session(midnight.AddHours(2), midnight.AddHours(3));
        removed.ArchiveState = SessionArchiveState.Purged;
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertManyAsync([cross, carry, active, hidden, removed]);

        var overview = await Service(fixture, now).ReadAsync(streamer.Id, 7, "America/New_York", true, false, default);
        var live = Assert.IsType<StreamerArchiveLiveOverview>(overview.Live);
        Assert.Equal(new DateOnly(2026, 10, 27), overview.StartDate);
        Assert.Equal(new DateOnly(2026, 11, 2), overview.EndDate);
        Assert.Equal(first, overview.FromUtc);
        Assert.Equal(now, overview.ToUtc);
        Assert.Equal(2, live.SessionCount);
        Assert.Equal(TimeSpan.FromMinutes(1610).TotalMilliseconds, live.DurationMs);
        Assert.Equal(new StreamerArchiveLiveDay(new DateOnly(2026, 10, 27), 0, 1_200_000), live.Daily[0]);
        Assert.Equal(new StreamerArchiveLiveDay(new DateOnly(2026, 10, 31), 1, 1_800_000), live.Daily[4]);
        Assert.Equal(new StreamerArchiveLiveDay(new DateOnly(2026, 11, 1), 0, 90_000_000), live.Daily[5]);
        Assert.Equal(new StreamerArchiveLiveDay(new DateOnly(2026, 11, 2), 1, 3_600_000), live.Daily[6]);
    }

    [MongoHttpFact]
    public async Task PlatformOverviewUsesPublishedSamplesAndDeduplicatesHistoricalCatalogEntries()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var streamer = new Streamer { Uid = 100, RoomId = 123 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = new BroadcastSession { StreamerId = streamer.Id, ArchiveState = SessionArchiveState.Purged };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);

        await fixture.Context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION).InsertManyAsync([
            new() { StreamerId = streamer.Id, ObservedAtUtc = now.AddDays(-3).AddHours(-1), CreatedAtUtc = now.AddDays(-3), Followers = 90, Status = "Complete" },
            new() { StreamerId = streamer.Id, ObservedAtUtc = now.AddDays(-3), CreatedAtUtc = now.AddDays(-3), Followers = 98, Status = "Complete" },
            new() { StreamerId = streamer.Id, ObservedAtUtc = now.AddDays(-1), CreatedAtUtc = now.AddDays(-1), Followers = 0, Status = "Complete" },
            new() { StreamerId = streamer.Id, ObservedAtUtc = now.AddHours(-1), CreatedAtUtc = now.AddHours(-1), Status = "Unavailable" }
        ]);
        await fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION).InsertManyAsync([
            new() { StreamerId = streamer.Id, StreamerUid = "100", RoomId = 123, ExpectedCount = 4, MemberCount = 2, State = "Published",
                IsActive = false, ObservedAtUtc = now.AddDays(-1), FinishedAtUtc = now.AddDays(-1), PublishedAtUtc = now.AddDays(-1) },
            new() { StreamerId = streamer.Id, StreamerUid = "100", RoomId = 123, ExpectedCount = 9, MemberCount = 9, State = "Running",
                ObservedAtUtc = now, FinishedAtUtc = now }
        ]);

        var firstSample = new AudienceMedalJob { Kind = "Session", State = "Completed", Total = 5,
            SessionId = session.Id, FinishedAtUtc = now.AddDays(-2).AddHours(-1) };
        var laterSample = new AudienceMedalJob { Kind = "Session", State = "Completed", Total = 3,
            SessionId = session.Id, FinishedAtUtc = now.AddDays(-2) };
        await fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION).InsertManyAsync([firstSample, laterSample]);
        var badge = new AudienceMedalSnapshot
        {
            Id = firstSample.Id + ":1", Uid = "1", Status = "Complete", Medals = [new("100", "主播", "牌子", 3, true)],
            ObservedAtUtc = firstSample.FinishedAtUtc!.Value
        };
        await fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION).InsertManyAsync([
            badge,
            badge with { Id = laterSample.Id + ":1", Medals = [], SameStateAsId = badge.Id, ObservedAtUtc = now.AddDays(-2) },
            new() { Id = laterSample.Id + ":2", Uid = "2", Status = "Partial", ObservedAtUtc = now.AddDays(-2) },
            new() { Id = laterSample.Id + ":3", Uid = "3", Status = "Hidden", ObservedAtUtc = now.AddDays(-2) }
        ]);

        PlatformCollectionJob Directory(DateTime from, DateTime observed, bool published) => new()
        {
            StreamerId = streamer.Id, StreamerUid = "100", Kind = "VideoDirectory", State = published ? "Completed" : "Queued", IsActive = !published,
            VideoFromUtc = from, ObservedAtUtc = observed, FinishedAtUtc = published ? observed : null, DirectoryComplete = published
        };
        var firstDirectory = Directory(now.Date.AddDays(-4), now.AddDays(-2), true);
        var latestDirectory = Directory(now.Date.AddDays(-3), now.AddDays(-1), true);
        var partialDirectory = Directory(now.Date.AddDays(-6), now, false);
        await fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION)
            .InsertManyAsync([firstDirectory, latestDirectory, partialDirectory]);

        PlatformVideo Video(PlatformCollectionJob directory, string bvid, DateTime published) => new()
        {
            DirectoryJobId = directory.Id, StreamerId = streamer.Id, StreamerUid = "100", Bvid = bvid,
            Title = "不应出现在统计里的明细", PublishedAtUtc = published, ObservedAtUtc = directory.ObservedAtUtc!.Value
        };
        await fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION).InsertManyAsync([
            Video(firstDirectory, "BV1ab411c7AB", now.AddDays(-3)), Video(latestDirectory, "BV1ab411c7AB", now.AddDays(-3)),
            Video(firstDirectory, "BV1ab411c7AC", now.AddDays(-2).AddHours(-1)), Video(latestDirectory, "BV1ab411c7AD", now.AddDays(-1).AddHours(-1)),
            Video(partialDirectory, "BV1ab411c7AE", now.AddDays(-5))
        ]);

        var overview = await Service(fixture, now).ReadAsync(streamer.Id, 7, "UTC", false, true, default);
        var platform = Assert.IsType<StreamerArchivePlatformOverview>(overview.Platform);
        Assert.Null(overview.Live);
        Assert.Equal(new StreamerArchiveFollowerOverview(now.AddDays(-1), 0, -90, 3), platform.Followers);
        Assert.Equal(new StreamerArchiveMedalOverview(now.AddDays(-2), 3, 2, 1, 2m / 3m), platform.Medals);
        Assert.Equal(new StreamerArchiveGuardOverview(now.AddDays(-1), 2, 4, 0.5m), platform.Guards);
        Assert.Equal(new StreamerArchiveVideoOverview(3, now.AddDays(-1), now.Date.AddDays(-3), true, false), platform.Videos);
        Assert.Equal(new long?[] { null, null, 0, 1, 1, 1, null }, platform.Daily.Select(item => item.PublishedVideos));
        Assert.Equal(98, platform.Daily[3].Followers);
        Assert.Equal(1, platform.Daily[4].MedalHolders);
        Assert.Null(platform.Daily[6].Followers);
    }

    private static StreamerArchiveOverviewService Service(HttpServerFixture fixture, DateTime now) =>
        new(fixture.Context, fixture.App.Services.GetRequiredService<ISettingsStore>(),
            fixture.App.Services.GetRequiredService<PlatformArchiveService>(), new ArchiveOverviewTestTimeProvider(now));
}
