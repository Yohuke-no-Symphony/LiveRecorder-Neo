using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证主播历史数据清理的授权、时间边界及被其他观测引用的数据。</summary>
public sealed class PlatformArchiveCleanupHttpTests
{
    [MongoHttpFact]
    public async Task MedalCleanupRequiresExplicitScopeAndPreservesSharedStatesAndFollowers()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var cut = DateTime.UnixEpoch.AddDays(20000);
        var streamer = new Streamer { Uid = 11, RoomId = 123 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = new BroadcastSession { StreamerId = streamer.Id };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        var oldJob = new AudienceMedalJob { SessionId = session.Id, Kind = "Session", State = "Completed", FinishedAtUtc = cut.AddDays(-1) };
        var keptJob = new AudienceMedalJob { SessionId = session.Id, Kind = "Session", State = "Completed", FinishedAtUtc = cut };
        await fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION).InsertManyAsync([oldJob, keptJob]);
        var observations = fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        var state = new AudienceMedalSnapshot
        {
            Id = oldJob.Id + ":42", Uid = "42", Status = "Complete", ObservedAtUtc = cut.AddDays(-1),
            Medals = [new("11", "主播", "牌子", 5, true)]
        };
        var external = state with { Id = "other-job:42", ObservedAtUtc = cut, SameStateAsId = state.Id, Medals = [] };
        var later = external with { Id = "another-job:42", ObservedAtUtc = cut.AddDays(1) };
        await observations.InsertManyAsync([state, external, later]);
        var followers = fixture.Context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION);
        await followers.InsertOneAsync(new() { StreamerId = streamer.Id, ObservedAtUtc = cut.AddDays(-1), Followers = 12 });
        var url = $"/api/archives/streamers/{streamer.Id}/cleanup";
        var request = new { kind = "medals", beforeUtc = cut };
        var reader = await fixture.CreateUserAsync("archive-cleanup-reader@example.test");
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{reader.Id}/permissions",
            new[] { PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.MANAGE_ARCHIVE_COLLECTION });
        grant.EnsureSuccessStatusCode();
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(reader.Email, HttpServerFixture.USER_PASSWORD);
        using var forbidden = await browser.SendAsync(HttpMethod.Post, url, request);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var invalid = await fixture.Admin.SendAsync(HttpMethod.Post, url, new { kind = "medals" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var invalidKind = await fixture.Admin.SendAsync(HttpMethod.Post, url, new { kind = "followers", all = true });
        Assert.Equal(HttpStatusCode.BadRequest, invalidKind.StatusCode);

        using var preview = await fixture.Admin.SendAsync(HttpMethod.Post, url + "/preview", request);
        preview.EnsureSuccessStatusCode();
        Assert.Equal(1L, (await preview.Content.ReadFromJsonAsync<JsonObject>())!["count"]!.GetValue<long>());
        Assert.True(await observations.Find(row => row.Id == state.Id).AnyAsync());
        using var changed = await fixture.Admin.SendAsync(HttpMethod.Post, url,
            new { kind = "medals", beforeUtc = cut, expectedCount = 2 });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.True(await observations.Find(row => row.Id == state.Id).AnyAsync());
        using var cleaned = await fixture.Admin.SendAsync(HttpMethod.Post, url,
            new { kind = "medals", beforeUtc = cut, expectedCount = 1 });
        cleaned.EnsureSuccessStatusCode();
        Assert.False(await observations.Find(row => row.Id == state.Id).AnyAsync());
        var restored = await observations.Find(row => row.Id == external.Id).SingleAsync();
        Assert.Null(restored.SameStateAsId);
        Assert.Equal(state.Medals, restored.Medals);
        Assert.Equal(external.Id, (await observations.Find(row => row.Id == later.Id).SingleAsync()).SameStateAsId);
        Assert.Equal(1, await followers.CountDocumentsAsync(row => row.StreamerId == streamer.Id));
        var history = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchivePage<PlatformArchivePoint>>(
            $"/api/archives/streamers/{streamer.Id}/snapshots?kind=medals");
        Assert.Equal(keptJob.Id, Assert.Single(history!.Items).Id);
        using var repeated = await fixture.Admin.SendAsync(HttpMethod.Post, url, request);
        Assert.Equal(0L, (await repeated.Content.ReadFromJsonAsync<JsonObject>())!["count"]!.GetValue<long>());

        var paths = fixture.App.Services.GetRequiredService<IAppPaths>();
        var journal = Path.Combine(paths.RecordsDirectory, ".work", "platform-archive-cleanup.json");
        await using (await PlatformArchiveCleanupService.AcquireCommandLockAsync(fixture.Context, paths, default))
        {
            await JsonFiles.WriteAsync(journal, new PlatformArchiveCleanupJournal(streamer.Id, streamer.RoomId, "11", "medals", null, false));
        }
        using var recovered = await fixture.Admin.SendAsync(HttpMethod.Post, url + "/preview", new { kind = "medals", all = true });
        Assert.Equal(0L, (await recovered.Content.ReadFromJsonAsync<JsonObject>())!["count"]!.GetValue<long>());
        Assert.False(File.Exists(journal));
    }

    [MongoHttpFact]
    public async Task VideoCleanupDropsOldVersionsKeepsNewRepliesAndRequiresANewFullScan()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var cut = DateTime.UnixEpoch.AddDays(20000);
        var streamer = new Streamer { Uid = 11, RoomId = 123 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var archive = fixture.App.Services.GetRequiredService<VideoCommentArchive>();
        const string BVID = "BV0000000001";
        var root = new PlatformCommentItem("11", "42", "旧作者", "旧内容", cut.AddDays(-2), null, null, 1, 1);
        var reply = new PlatformCommentItem("22", "43", "新作者", "保留内容", cut.AddDays(-2), "11", "11", 0, null);
        var capture = new PlatformCollectionJob
        {
            StreamerId = streamer.Id, Bvid = BVID, Aid = "100", Kind = PlatformCollectionAssignment.VIDEO_COMMENTS,
            State = "Completed", IsActive = false, FinishedAtUtc = cut.AddDays(1), CreatedAtUtc = cut
        };
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        await jobs.InsertOneAsync(capture);
        var directory = new PlatformCollectionJob
        {
            StreamerId = streamer.Id, StreamerUid = "11", Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY,
            State = "Completed", DirectoryComplete = true, IsActive = false, ObservedAtUtc = cut.AddMinutes(-1),
            FinishedAtUtc = cut.AddMinutes(-1)
        };
        var retained = new PlatformCollectionJob
        {
            StreamerId = streamer.Id, StreamerUid = "11", Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY,
            State = "Completed", DirectoryComplete = true, IsActive = false, ObservedAtUtc = cut, FinishedAtUtc = cut
        };
        await jobs.InsertManyAsync([directory, retained]);
        var videos = fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION);
        await videos.InsertManyAsync(new[] { directory, retained }.Select(job => new PlatformVideo
        {
            StreamerId = streamer.Id, StreamerUid = "11", Bvid = BVID, Aid = "100", DirectoryJobId = job.Id,
            ObservedAtUtc = job.ObservedAtUtc!.Value, PublishedAtUtc = cut.AddYears(-1), Title = "同一投稿"
        }));
        var statistics = fixture.Context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
        await statistics.InsertManyAsync(new[] { cut.AddMinutes(-1), cut }.Select(date => new PlatformVideoStatisticsSnapshot
        {
            StreamerId = streamer.Id, StreamerUid = "11", Bvid = BVID, ObservedAtUtc = date, Views = 25
        }));
        await archive.WritePageAsync(capture, new("100", null, 1, 20, false, [root]), cut.AddHours(-1), default, cut);
        await archive.WritePageAsync(capture, new("100", "11", 1, 10, false, [reply]), cut, default, cut);
        var path = $"/api/archives/streamers/{streamer.Id}/cleanup";
        var request = new { kind = "videos", beforeUtc = cut };
        var active = new PlatformCollectionJob { StreamerId = streamer.Id, Kind = PlatformCollectionAssignment.VIDEO_STATISTICS };
        await jobs.InsertOneAsync(active);
        using var conflict = await fixture.Admin.SendAsync(HttpMethod.Post, path, request);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        await jobs.DeleteOneAsync(row => row.Id == active.Id);
        using var result = await fixture.Admin.SendAsync(HttpMethod.Post, path, request);
        result.EnsureSuccessStatusCode();
        Assert.Equal(3L, (await result.Content.ReadFromJsonAsync<JsonObject>())!["count"]!.GetValue<long>());
        Assert.Equal(retained.Id, (await videos.Find(row => row.StreamerId == streamer.Id).SingleAsync()).DirectoryJobId);
        Assert.Equal(cut, (await statistics.Find(row => row.StreamerId == streamer.Id).SingleAsync()).ObservedAtUtc);
        var page = await archive.ThreadAsync(streamer.Id, BVID, null, 1, cut.AddDays(2), default);
        Assert.Equal("Partial", page.Coverage);
        Assert.Equal(1, page.ArchivedCount);
        var parent = Assert.Single(page.Items);
        Assert.True(parent.IsClearedParent);
        Assert.Equal("", parent.Text);
        Assert.Equal("", parent.Uid);
        Assert.Equal(reply.Text, Assert.Single((await archive.ThreadAsync(streamer.Id, BVID, root.Rpid, 1, cut.AddDays(2), default)).Items).Text);
        Assert.False(await archive.HasAuthorAsync(root.Uid, root.Name, cut.AddDays(2), default));
        Assert.True(await archive.HasAuthorAsync(reply.Uid, reply.Name, cut.AddDays(2), default));
        Assert.Empty(await archive.ReadRootArchiveStartsAsync(streamer.Id, [BVID], default));
        using var clear = await fixture.Admin.SendAsync(HttpMethod.Post, path, new { kind = "videos", all = true });
        clear.EnsureSuccessStatusCode();
        var empty = await archive.ThreadAsync(streamer.Id, BVID, null, 1, cut.AddDays(2), default);
        Assert.Equal("NotCollected", empty.Coverage);
        Assert.Empty(empty.Items);
        Assert.False(await archive.HasAuthorAsync(reply.Uid, reply.Name, cut.AddDays(2), default));
    }
}
