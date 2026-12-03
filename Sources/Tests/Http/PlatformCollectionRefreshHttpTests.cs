using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证采集设置一键排队的授权、范围及重试。</summary>
public sealed class PlatformCollectionRefreshHttpTests
{
    private const string PATH = "/api/collection/refresh";

    [MongoHttpFact]
    public async Task RequiresCollectionManagementAndReturnsZeroForEmptySavedConfiguration()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await StartAsync(fixture);
        var account = await fixture.CreateUserAsync("refresh-collection-manager@example.test");
        using var manager = fixture.NewBrowser();
        await manager.LoginAsync(account.Email, HttpServerFixture.USER_PASSWORD);
        using (var denied = await manager.SendAsync(HttpMethod.Post, PATH + "?kind=followers"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using (var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{account.Id}/permissions",
                   new[] { PermissionIds.MANAGE_ARCHIVE_COLLECTION }))
        {
            grant.EnsureSuccessStatusCode();
        }
        Assert.Equal(new(0, 0), await RefreshAsync(manager));

        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(new()
        {
            RoomId = 123, Uid = 100, DataCollectionEnabled = true, IsMonitored = false, Enabled = false
        });
        var saved = await manager.Client.GetFromJsonAsync<PlatformCollectionSettings>("/api/collection/settings");
        var disabled = saved! with { FollowersEnabled = false, GuardsEnabled = false, MedalsEnabled = false, VideosEnabled = false };
        using (var updated = await manager.SendAsync(HttpMethod.Put, "/api/collection/settings", disabled))
        {
            updated.EnsureSuccessStatusCode();
        }
        Assert.Equal(new(0, 0), await RefreshAsync(manager));
        Assert.Equal(new(0, 0), await RefreshAsync(manager, "videos"));
        Assert.Equal(0, await fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION).CountDocumentsAsync(_ => true));
        Assert.Equal(0, await fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION).CountDocumentsAsync(_ => true));
        Assert.Equal(0, await fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION).CountDocumentsAsync(_ => true));
    }

    [MongoHttpFact]
    public async Task SingleTargetAndBulkKindRefreshQueueOnlyTheSelectedTargetsAndBusinessType()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await StartAsync(fixture);
        var settings = fixture.App.Services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(current =>
        {
            current.DataCollection = current.EffectiveDataCollection() with
            {
                FollowersEnabled = true, MedalsEnabled = true, GuardsEnabled = true, VideosEnabled = true
            };
            return current;
        });
        var first = new Streamer { RoomId = 111, Uid = 101, DataCollectionEnabled = true };
        var second = new Streamer { RoomId = 222, Uid = 202, DataCollectionEnabled = true };
        var disabled = new Streamer { RoomId = 333, Uid = 303, DataCollectionEnabled = false };
        await fixture.Context.Collection<Streamer>("streamers").InsertManyAsync([first, second, disabled]);
        var firstSession = Session(first, DateTime.UtcNow.AddHours(-3));
        var secondSession = Session(second, DateTime.UtcNow.AddHours(-1));
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertManyAsync(
            [firstSession, secondSession, Session(disabled, DateTime.UtcNow)]);
        var platform = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var guards = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var medals = fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        foreach (var invalid in new[] { "", "unknown", "followers&kind=videos" })
        {
            using var rejected = await fixture.Admin.SendAsync(HttpMethod.Post, $"{PATH}?kind={invalid}");
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        var kinds = new[] { "followers", "videos", "guards", "medals" };
        var completedKinds = 0;
        foreach (var kind in kinds)
        {
            using var response = await fixture.Admin.SendAsync(HttpMethod.Post, $"/api/archives/streamers/{first.Id}/collection/refresh", new { kind });
            response.EnsureSuccessStatusCode();
            var targets = await TargetsAsync(kind);
            Assert.Equal(new[] { kind == "medals" ? firstSession.Id : first.Id }, targets);
            Assert.Equal(new(1, 1), await RefreshAsync(fixture.Admin, kind));
            Assert.Equal(new(0, 2), await RefreshAsync(fixture.Admin, kind));
            if (kind == "videos")
            {
                Assert.Equal(new(0, 2), await RefreshAsync(fixture.Admin, "VideoStatistics"));
            }
            var expected = kind == "medals" ? new[] { firstSession.Id, secondSession.Id } : [first.Id, second.Id];
            Assert.Equal(expected.Order(), (await TargetsAsync(kind)).Order());
            completedKinds++;
            var total = await platform.CountDocumentsAsync(_ => true) + await guards.CountDocumentsAsync(_ => true)
                + await medals.CountDocumentsAsync(_ => true);
            Assert.Equal(2 * completedKinds, total);
        }

        async Task<List<string>> TargetsAsync(string kind)
        {
            if (kind == "medals")
            {
                return await medals.Find(_ => true).Project(row => row.SessionId!).ToListAsync();
            }
            if (kind == "guards")
            {
                return await guards.Find(_ => true).Project(row => row.StreamerId).ToListAsync();
            }
            var jobKind = kind == "videos" ? "VideoDirectory" : "Followers";
            return await platform.Find(row => row.Kind == jobKind).Project(row => row.StreamerId).ToListAsync();
        }
    }

    [MongoHttpFact]
    public async Task ManualGuardRefreshDoesNotReuseAnotherStreamersActiveJobForTheSameRoom()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await StartAsync(fixture);
        var target = new Streamer { RoomId = 1234, Uid = 100, DataCollectionEnabled = true };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(target);
        var snapshots = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var historical = new AudienceGuardSnapshot { StreamerId = "former-owner", RoomId = target.RoomId, StreamerUid = "300" };
        await snapshots.InsertOneAsync(historical);
        using var blocked = await fixture.Admin.SendAsync(HttpMethod.Post, $"/api/archives/streamers/{target.Id}/collection/refresh",
            new { kind = "guards" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(new(0, 1), await RefreshAsync(fixture.Admin, "guards"));
        Assert.Equal(historical.Id, (await snapshots.Find(_ => true).SingleAsync()).Id);
    }

    [MongoHttpFact]
    public async Task ConcurrentRefreshesDeduplicateAndFailedWorkCanBeQueuedAgain()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await StartAsync(fixture);
        var settings = fixture.App.Services.GetRequiredService<ISettingsStore>();
        var configured = await settings.UpdateAsync(current =>
        {
            current.DataCollection = current.EffectiveDataCollection() with
            {
                FollowersEnabled = true, GuardsEnabled = true, MedalsEnabled = true,
                CollectMedalsAfterUpload = false, VideosEnabled = true, VideoLookbackDays = 14
            };
            return current;
        });
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        var first = new Streamer { Uid = 100, RoomId = 123, IsMonitored = false, Enabled = false, DataCollectionEnabled = true };
        var second = new Streamer { Uid = 200, RoomId = 234, DataCollectionEnabled = true, CaptureMode = RecordingCaptureMode.DataOnly };
        var disabled = new Streamer { Uid = 300, RoomId = 345, DataCollectionEnabled = false };
        await streamers.InsertManyAsync([first, second, disabled]);

        var now = DateTime.UtcNow;
        var sessions = fixture.Context.Collection<BroadcastSession>("sessions");
        var eligible = Session(first, now.AddHours(-6));
        var earlier = Session(first, now.AddHours(-7));
        var live = Session(first, now.AddHours(-1));
        live.EndedAtUtc = null;
        live.State = "Recording";
        var hidden = Session(first, now.AddHours(-5));
        hidden.IsHidden = true;
        var missing = Session(first, now.AddHours(-4));
        missing.ArchiveState = SessionArchiveState.Missing;
        var purged = Session(first, now.AddHours(-3));
        purged.ArchiveState = SessionArchiveState.Purged;
        var unsealed = Session(first, now.AddHours(-2));
        unsealed.ProjectionReady = false;
        var noData = Session(second, now.AddHours(-1));
        noData.HasDanmu = false;
        noData.ArchiveState = SessionArchiveState.NotCaptured;
        await sessions.InsertManyAsync([eligible, earlier, live, hidden, missing, purged, unsealed, noData, Session(disabled, now.AddHours(-1))]);

        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var followers = new PlatformCollectionJob { StreamerId = first.Id, StreamerUid = "100", Kind = "Followers", State = "Running" };
        var oldDirectory = new PlatformCollectionJob
        {
            StreamerId = first.Id, StreamerUid = "100", Kind = "VideoDirectory", State = "Completed", IsActive = false,
            DirectoryComplete = true, ItemCount = 1, ObservedAtUtc = now.AddDays(-1), FinishedAtUtc = now.AddDays(-1)
        };
        await jobs.InsertManyAsync([followers, oldDirectory]);
        await fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION).InsertOneAsync(new()
        {
            DirectoryJobId = oldDirectory.Id, StreamerId = first.Id, StreamerUid = "100", Bvid = "BV1ab411c7AB"
        });
        var guardCollection = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        await guardCollection.InsertOneAsync(new() { StreamerId = second.Id, RoomId = second.RoomId, StreamerUid = "200", State = "Running" });

        var outcomes = await Task.WhenAll(RefreshAsync(fixture.Admin), RefreshAsync(fixture.Admin));
        Assert.Equal(new[] { new PlatformCollectionRefreshResult(0, 8), new(5, 3) }, outcomes.OrderBy(result => result.Queued));
        Assert.Equal(new(0, 8), await RefreshAsync(fixture.Admin));

        var active = await jobs.Find(row => row.IsActive).ToListAsync();
        Assert.Equal(4, active.Count);
        Assert.DoesNotContain(active, row => row.StreamerId == disabled.Id || row.Kind == "VideoStatistics");
        Assert.Equal(followers.Id, Assert.Single(active, row => row.StreamerId == first.Id && row.Kind == "Followers").Id);
        foreach (var directory in active.Where(row => row.Kind == "VideoDirectory"))
        {
            Assert.Equal(directory.CreatedAtUtc.AddDays(-14), directory.VideoFromUtc);
            Assert.Equal("User", directory.Provenance?.Origin);
            Assert.False(string.IsNullOrWhiteSpace(directory.Provenance?.InitiatorUserId));
        }
        var guard = Assert.Single(await guardCollection.Find(row => row.StreamerId == first.Id).ToListAsync());
        Assert.Equal("User", guard.Provenance?.Origin);
        var medalJobs = fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        var medal = Assert.Single(await medalJobs.Find(row => true).ToListAsync());
        Assert.Equal("Session", medal.Kind);
        Assert.Equal(guard.Provenance!.InitiatorUserId, medal.OwnerId);
        Assert.Equal(eligible.Id, medal.SessionId);
        Assert.Equal(configured.EffectiveDataCollection(), (await settings.GetAsync()).EffectiveDataCollection());
        var firstStored = await streamers.Find(row => row.Id == first.Id).SingleAsync();
        Assert.False(firstStored.IsMonitored);
        Assert.False(firstStored.Enabled);
        Assert.Equal(RecordingCaptureMode.DataOnly, (await streamers.Find(row => row.Id == second.Id).SingleAsync()).CaptureMode);

        await jobs.UpdateOneAsync(row => row.Id == followers.Id, Builders<PlatformCollectionJob>.Update.Set(row => row.IsActive, false)
            .Set(row => row.State, "Failed").Set(row => row.FinishedAtUtc, DateTime.UtcNow));
        await guardCollection.UpdateOneAsync(row => row.Id == guard.Id, Builders<AudienceGuardSnapshot>.Update.Set(row => row.IsActive, false)
            .Set(row => row.State, "Failed").Set(row => row.FinishedAtUtc, DateTime.UtcNow));
        Assert.Equal(new(2, 6), await RefreshAsync(fixture.Admin));
        Assert.Equal(1, await jobs.CountDocumentsAsync(row => row.StreamerId == first.Id && row.Kind == "Followers" && row.IsActive));
        Assert.Equal(1, await guardCollection.CountDocumentsAsync(row => row.StreamerId == first.Id && row.IsActive));
        Assert.Equal(1, await medalJobs.CountDocumentsAsync(_ => true));
    }

    private static BroadcastSession Session(Streamer streamer, DateTime end) => new()
    {
        StreamerId = streamer.Id, RoomId = streamer.RoomId, State = "Completed", StartedAtUtc = end.AddMinutes(-20),
        EndedAtUtc = end, HasDanmu = true, ArchiveState = SessionArchiveState.Available, MediaState = SessionMediaState.Purged
    };

    private static async Task StartAsync(HttpServerFixture fixture)
    {
        await fixture.InstallAsync();
        foreach (var worker in fixture.App.Services.GetServices<IHostedService>()
                     .Where(worker => worker is PlatformCollector or AudienceGuardCollector or AudienceMedalCollector or RecordingSupervisor))
        {
            await worker.StopAsync(default);
        }
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
    }

    private static async Task<PlatformCollectionRefreshResult> RefreshAsync(HttpBrowser browser, string? kind = null)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, kind is null ? PATH : $"{PATH}?kind={kind}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PlatformCollectionRefreshResult>())!;
    }
}
