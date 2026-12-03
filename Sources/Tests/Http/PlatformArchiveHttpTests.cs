using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证平台快照、跨快照比较以及网页和 AI 的观众权限。</summary>
public sealed class PlatformArchiveHttpTests
{
    [MongoHttpFact]
    public async Task ManualMedalCollectionExplainsMissingArchiveAndAcceptsACompletedDataOnlySession()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.App.Services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(settings =>
        {
            settings.DataCollection = settings.EffectiveDataCollection() with { MedalsEnabled = true };
            return settings;
        });
        var streamer = new Streamer { Uid = 90, RoomId = 123, DataCollectionEnabled = true, IsMonitored = false, Enabled = false };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var sessions = fixture.Context.Collection<BroadcastSession>("sessions");
        var endedAt = DateTime.UtcNow;
        var session = new BroadcastSession
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, State = "Completed", EndedAtUtc = endedAt,
            StartedAtUtc = endedAt.AddHours(-1), HasDanmu = true, CaptureMode = RecordingCaptureMode.DataOnly,
            MediaState = SessionMediaState.None, ArchiveState = SessionArchiveState.Missing
        };
        await sessions.InsertOneAsync(session);
        var jobs = fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        var path = $"/api/archives/streamers/{streamer.Id}/collection/refresh";
        var request = new { kind = "medals" };

        using var missing = await fixture.Admin.SendAsync(HttpMethod.Post, path, request);

        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        var problem = await missing.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(nameof(MessageCode.AUDIENCE_MEDAL_SESSION_UNAVAILABLE), problem!["code"]!.GetValue<string>());
        Assert.Equal(0, await jobs.CountDocumentsAsync(_ => true));

        await sessions.UpdateOneAsync(row => row.Id == session.Id,
            Builders<BroadcastSession>.Update.Set(row => row.ArchiveState, SessionArchiveState.Available));
        using var first = await fixture.Admin.SendAsync(HttpMethod.Post, path, request);
        using var repeated = await fixture.Admin.SendAsync(HttpMethod.Post, path, request);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(session.Id, Assert.Single(await jobs.Find(_ => true).ToListAsync()).SessionId);
    }

    [MongoHttpFact]
    public async Task PublishedVideoCardsReturnTheLatestValidViewCountsAndMetadataForEachPage()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var now = DateTime.UtcNow;
        var streamer = new Streamer { Uid = 90, RoomId = 123, DataCollectionEnabled = false, Enabled = false };
        var directory = new PlatformCollectionJob
        {
            StreamerId = streamer.Id, StreamerUid = "90", Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY,
            State = "Completed", IsActive = false, DirectoryComplete = true,
            ObservedAtUtc = now.AddHours(-10), FinishedAtUtc = now.AddHours(-9)
        };
        var videos = Enumerable.Range(0, 31).Select(index => new PlatformVideo
        {
            StreamerId = streamer.Id, StreamerUid = directory.StreamerUid, DirectoryJobId = directory.Id,
            Bvid = "BV" + index.ToString("D10", System.Globalization.CultureInfo.InvariantCulture),
            Title = index == 30 ? "投稿 [LIVE.1] 回放" : $"投稿 {index}", PublishedAtUtc = now.AddDays(-index - 1),
            ObservedAtUtc = directory.ObservedAtUtc!.Value,
            DurationSeconds = index == 0 ? 125 : null, CoverUrl = index == 0 ? "https://i0.hdslb.com/video.jpg" : null
        }).ToArray();
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var snapshots = fixture.Context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
        await jobs.InsertOneAsync(directory);
        await fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION).InsertManyAsync(videos);

        await AddViewsAsync(videos[0], 101, now.AddHours(-8));
        await AddViewsAsync(videos[0], 7, now.AddHours(-7));
        await AddViewsAsync(videos[0], null, now.AddHours(-6));
        await AddViewsAsync(videos[0], 300, now.AddHours(-5), status: "Unavailable");
        await AddViewsAsync(videos[0], 400, now.AddHours(-4), active: true);
        await AddViewsAsync(videos[0], 500, now.AddHours(-3), publishedAt: now.AddDays(1));
        await AddViewsAsync(videos[0], 600, now.AddHours(-2), foreignJob: true);
        await AddViewsAsync(videos[0], 700, now.AddHours(-1), createdAt: now.AddDays(1));
        await AddViewsAsync(videos[0], 800, now.AddDays(1), publishedAt: now.AddHours(-1), createdAt: now.AddHours(-1));
        await AddViewsAsync(videos[1], 0, now.AddHours(-6));
        await AddViewsAsync(videos[30], 84, now.AddHours(-6));

        var path = $"/api/archives/streamers/{streamer.Id}/videos";
        var first = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchiveVideos>(path);
        Assert.NotNull(first);
        Assert.Equal(30, first.Items.Count);
        Assert.Equal(31, first.Total);
        Assert.Equal(2, first.NextPage);
        Assert.Equal(videos[0].Bvid, first.Items[0].Bvid);
        Assert.Equal(videos[0].CoverUrl, first.Items[0].CoverUrl);
        Assert.Equal(125, first.Items[0].DurationSeconds);
        Assert.Equal(7, first.Items[0].LatestViews);
        Assert.Equal(0, first.Items[1].LatestViews);
        Assert.Null(first.Items[2].LatestViews);
        Assert.Null(first.Items[2].CoverUrl);
        Assert.Null(first.Items[2].DurationSeconds);

        var second = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchiveVideos>(path + "?page=2");
        Assert.Null(second!.NextPage);
        var last = Assert.Single(second.Items);
        Assert.Equal(videos[30].Bvid, last.Bvid);
        Assert.Equal(84, last.LatestViews);

        var byTitle = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchiveVideos>(
            path + "?query=" + Uri.EscapeDataString("  [live.1]  "));
        Assert.Equal(1, byTitle!.Total);
        Assert.Null(byTitle.NextPage);
        Assert.Equal(last, Assert.Single(byTitle.Items));
        var byBvid = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchiveVideos>(path + "?bvid=" + last.Bvid);
        Assert.Equal(1, byBvid!.Total);
        Assert.Equal(last, Assert.Single(byBvid.Items));
        var empty = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchiveVideos>(path + "?query=.%2A");
        Assert.Equal(0, empty!.Total);
        Assert.Empty(empty.Items);

        var service = fixture.App.Services.GetRequiredService<PlatformArchiveService>();
        var frozen = await service.VideosAsync(streamer.Id, 1, now.AddHours(-7.5), default, showCurrentState: false);
        Assert.Equal(101, frozen.Items[0].LatestViews);

        async Task AddViewsAsync(PlatformVideo video, long? views, DateTime observedAt, string status = "Complete",
            bool active = false, DateTime? publishedAt = null, DateTime? createdAt = null, bool foreignJob = false)
        {
            var job = new PlatformCollectionJob
            {
                StreamerId = foreignJob ? "another-streamer" : streamer.Id, StreamerUid = directory.StreamerUid,
                Bvid = video.Bvid, DirectoryJobId = directory.Id, Kind = PlatformCollectionAssignment.VIDEO_STATISTICS,
                IsActive = active, State = active ? "Running" : "Completed",
                FinishedAtUtc = active ? null : publishedAt ?? observedAt
            };
            await jobs.InsertOneAsync(job);
            await snapshots.InsertOneAsync(new()
            {
                Id = job.Id, StreamerId = streamer.Id, StreamerUid = directory.StreamerUid, Bvid = video.Bvid,
                CreatedAtUtc = createdAt ?? observedAt, ObservedAtUtc = observedAt, Status = status, Views = views
            });
        }
    }

    [Fact]
    public void ComparesOnlyKnownCountersAndAllowsNegativeDeltas()
    {
        var delta = PlatformArchiveService.Difference(new Dictionary<string, decimal?>
        {
            ["followers"] = 6, ["unknown"] = null, ["missingAfter"] = 5
        }, new Dictionary<string, decimal?> { ["followers"] = 0, ["unknown"] = 3, ["missingBefore"] = 0 });
        Assert.Equal(-6m, delta["followers"]);
        Assert.Null(delta["unknown"]);
        Assert.Null(delta["missingAfter"]);
        Assert.Null(delta["missingBefore"]);
    }

    [MongoHttpFact]
    public async Task ArchiveReaderCanCompareAndUseAiButNeedsSeparatePermissionForAudience()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = new Streamer { Name = "资料主播", Uid = 90, RoomId = 123, DataCollectionEnabled = false };
        var before = new PlatformFollowerSnapshot { StreamerId = streamer.Id, StreamerUid = "90", Followers = 25, Status = "Complete",
            ObservedAtUtc = DateTime.UtcNow.AddDays(-2) };
        var after = new PlatformFollowerSnapshot { StreamerId = streamer.Id, StreamerUid = "90", Followers = 0, Status = "Complete",
            ObservedAtUtc = DateTime.UtcNow.AddDays(-1) };
        var guard = new AudienceGuardSnapshot
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, StreamerUid = "90", State = "Published",
            IsActive = false, MemberCount = 1, ExpectedCount = 1, FinishedAtUtc = before.ObservedAtUtc, PublishedAtUtc = before.ObservedAtUtc
        };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        await fixture.Context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION).InsertManyAsync([before, after]);
        await fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION).InsertOneAsync(guard);
        await fixture.Context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION).InsertOneAsync(new()
        {
            SnapshotId = guard.Id, Uid = "9007199254740993", UserName = "归档昵称",
            AvatarUrl = "https://i0.hdslb.com/bfs/face/guard.jpg", GuardLevel = 3, AccompanyDays = 0
        });

        var reader = await fixture.CreateUserAsync("platform-archive-reader@example.test");
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{reader.Id}/permissions",
            new[] { PermissionIds.AGENT_USE, PermissionIds.VIEW_LIVE_ARCHIVES });
        grant.EnsureSuccessStatusCode();
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(reader.Email, HttpServerFixture.USER_PASSWORD);

        var path = $"/api/archives/streamers/{streamer.Id}/snapshots";
        var guards = await browser.Client.GetFromJsonAsync<PlatformArchivePage<PlatformArchivePoint>>(path + "?kind=guards");
        Assert.Equal(guard.MemberCount, Assert.Single(guards!.Items).Metrics["memberCount"]);
        var compare = await browser.Client.GetFromJsonAsync<PlatformArchiveComparison>(
            path + $"/compare?kind=followers&beforeId={before.Id}&afterId={after.Id}");
        Assert.Equal(-25, compare!.Delta["followers"]);
        var audienceUrl = path + $"/{guard.Id}/audience?kind=guards";
        using var allowed = await browser.Client.GetAsync(audienceUrl);
        allowed.EnsureSuccessStatusCode();
        using var deniedManage = await browser.Client.GetAsync($"/api/archives/streamers/{streamer.Id}/collection");
        Assert.Equal(HttpStatusCode.Forbidden, deniedManage.StatusCode);

        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var args = new JsonObject { ["streamerId"] = streamer.Id, ["kind"] = "followers" };
        var aiResult = await tools.ReadAsync(reader.Id, "read_archive_snapshots", args, DateTime.UtcNow, default);
        Assert.Equal(after.Id, aiResult["data"]!["items"]![0]!["id"]!.GetValue<string>());
        args["kind"] = "guards";
        args["snapshotId"] = guard.Id;
        var roster = await tools.ReadAsync(reader.Id, "read_archive_snapshots", args, DateTime.UtcNow, default);
        Assert.Contains("9007199254740993", roster.ToJsonString());

        var audience = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchivePage<PlatformArchiveAudience>>(audienceUrl);
        Assert.Equal(new PlatformArchiveAudience("9007199254740993", 3, 0, UserName: "归档昵称",
            AvatarUrl: "https://i0.hdslb.com/bfs/face/guard.jpg"), Assert.Single(audience!.Items));
    }

    [MongoHttpFact]
    public async Task LegacyTargetUpgradePreservesKnownEligibilityAndExplicitOff()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        foreach (var worker in fixture.App.Services.GetServices<IHostedService>().OfType<PlatformCollector>())
        {
            await worker.StopAsync(default);
        }
        var monitored = new Streamer { Uid = 1, RoomId = 100 };
        var sealedOnly = new Streamer { Uid = 2, RoomId = 200, Enabled = false, IsMonitored = false };
        var explicitlyOff = new Streamer { Uid = 3, RoomId = 300, DataCollectionEnabled = false };
        var untouched = new Streamer { Uid = 4, RoomId = 400, Enabled = false };
        var targets = fixture.Context.Collection<Streamer>("streamers");
        await targets.InsertManyAsync([monitored, sealedOnly, explicitlyOff, untouched]);
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(new()
        {
            StreamerId = sealedOnly.Id, RoomId = sealedOnly.RoomId, EndedAtUtc = DateTime.UtcNow,
            ProjectionReady = true, ArchiveState = SessionArchiveState.Available
        });
        await LegacyPlatformCollectionTargets.InitializeAsync(fixture.Context, default);
        await LegacyPlatformCollectionTargets.InitializeAsync(fixture.Context, default);
        var migrated = (await targets.Find(FilterDefinition<Streamer>.Empty).ToListAsync()).ToDictionary(row => row.Id);
        Assert.True(migrated[monitored.Id].DataCollectionEnabled);
        Assert.True(migrated[sealedOnly.Id].DataCollectionEnabled);
        Assert.False(migrated[explicitlyOff.Id].DataCollectionEnabled);
        Assert.False(migrated[untouched.Id].DataCollectionEnabled);
    }

    [MongoHttpFact]
    public async Task CompletedDataOnlySessionPrefillsTheWholeOperatingDayWithoutCrossingItsEnd()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var settings = await fixture.App.Services.GetRequiredService<ISettingsStore>().GetAsync(default);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        var cutoffMinute = settings.OperationsAnalyticsDefaults.Parameters.OperatingDayStartMinute;
        var day = new DateOnly(2026, 10, 4);
        var boundary = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue).AddMinutes(cutoffMinute), zone);
        var session = new BroadcastSession
        {
            RoomId = 123, ProjectionReady = true, ArchiveState = SessionArchiveState.Available, MediaState = SessionMediaState.None,
            StartedAtUtc = boundary.AddMinutes(-60), EndedAtUtc = boundary
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        var result = await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsQuery>($"/api/operations-analytics/session-scope/{session.Id}");
        Assert.Equal(new[] { "123" }, result!.RoomIds);
        Assert.Equal(day.AddDays(-1), result.StartDate);
        Assert.Equal(day.AddDays(-1), result.EndDate);
    }
}
