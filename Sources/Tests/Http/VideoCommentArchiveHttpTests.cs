using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证投稿评论历史、分页归属、采集覆盖状态及 HTTP 明细授权。</summary>
public sealed class VideoCommentArchiveHttpTests
{
    private const string BVID = "BV1xx411c7mD";

    [MongoHttpFact]
    public async Task ChangedVersionsFreezeAtReadTimeAndRetriesKeepEachFloorUnique()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var archive = fixture.App.Services.GetRequiredService<VideoCommentArchive>();
        var originalTime = DateTime.UnixEpoch.AddDays(20000);
        var root = new PlatformCommentItem("11", "121", "根楼作者", "主评", originalTime, null, null, 0, 1);
        var reply = new PlatformCommentItem("22", "9007199254740993", "过去昵称", "第一次发言", originalTime.AddHours(1), "11", "11", 0, null);
        var rootJob = Job("s1", false);
        var replyJob = Job("s1", true);
        var roots = new PlatformCommentPage("17", null, 1, 20, false, [root, root]);
        var replies = new PlatformCommentPage("17", "11", 1, 10, false, [reply]);
        await archive.WritePageAsync(rootJob, roots, originalTime.AddDays(1), default);
        await archive.WritePageAsync(replyJob, replies, originalTime.AddDays(1), default);
        await archive.WritePageAsync(replyJob, replies, originalTime.AddDays(1), default);
        var cutoff = DateTime.UtcNow;
        var updatedAt = cutoff.AddMinutes(1);
        await archive.WritePageAsync(Job("s1", true), replies with { Items = [reply with { Name = "新昵称", Text = "已编辑", Likes = 2 }] }, updatedAt, default);
        await archive.WritePageAsync(Job("s1", true), replies, updatedAt.AddMinutes(1), default);
        var asOf = updatedAt.AddHours(1);

        var frozen = await archive.ReadAsync(null, null, reply.Uid, null, cutoff, 1, default);
        Assert.Equal("第一次发言", Assert.Single(frozen.Items).Text);
        var edited = await archive.ReadAsync(null, null, reply.Uid, null, updatedAt, 1, default);
        Assert.Equal(2, Assert.Single(edited.Items).Likes);
        var reverted = await archive.ReadAsync(null, BVID, null, reply.Rpid, asOf, 1, default);
        Assert.Equal("过去昵称", Assert.Single(reverted.Items).Name);
        Assert.Empty((await archive.ReadAsync("s2", BVID, null, reply.Rpid, asOf, 1, default)).Items);
        Assert.Empty((await archive.ReadAsync(null, null, reply.Uid, null, asOf, 1, default, toUtc: reply.PublishedAtUtc)).Items);
        var found = await archive.SearchAuthorsAsync(null, "新昵称", null, asOf, 1, default);
        Assert.Equal(reply.Uid, Assert.Single(found.Items).Uid);
        Assert.False(await archive.HasAuthorAsync(reply.Uid, "新昵称", cutoff, default));
        var thread = await archive.ThreadAsync("s1", BVID, null, 1, asOf, default);
        Assert.Equal(2, thread.ArchivedCount);
        Assert.Equal(1, thread.ArchivedReplies["11"]);
        Assert.Equal("11", Assert.Single(thread.Items).Rpid);
        Assert.Equal("22", Assert.Single((await archive.ThreadAsync("s1", BVID, "11", 1, asOf, default)).Items).Rpid);
    }

    [MongoHttpFact]
    public async Task CommentResamplingEnrichesLegacyDocumentsAndIgnoresEquivalentEmoticonMaps()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var archive = fixture.App.Services.GetRequiredService<VideoCommentArchive>();
        var versions = fixture.Context.Collection<VideoCommentVersion>(VideoCommentVersion.COLLECTION);
        const string STREAMER = "s1";
        var url = $"/api/archives/streamers/{STREAMER}/videos/{BVID}/comments";
        var initialObservation = DateTime.UnixEpoch.AddDays(20000);
        var root = new PlatformCommentItem("11", "121", "根楼作者", "[打call][UP_121_打call][打call]",
            initialObservation.AddHours(-1), null, null, 0, 0);
        var page = new PlatformCommentPage("17", null, 1, 20, false, [root]);
        var publicEmoticon = new PlatformCommentEmoticon("[打call]", "https://i0.hdslb.com/bfs/emote/public.png");
        var creatorEmoticon = new PlatformCommentEmoticon("[UP_121_打call]", "https://i1.hdslb.com/bfs/emote/creator.png");

        await archive.WritePageAsync(Job(STREAMER, false), page, initialObservation, default);
        await versions.UpdateOneAsync(row => row.Comment.Rpid == root.Rpid,
            Builders<VideoCommentVersion>.Update.Unset(row => row.Comment.Emoticons));
        var legacy = Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Items);
        Assert.Equal(root.Text, legacy.Text);
        Assert.Null(legacy.Emoticons);

        var enriched = root with { Emoticons = [publicEmoticon, creatorEmoticon] };
        var enrichedJob = Job(STREAMER, false);
        await archive.WritePageAsync(enrichedJob, page with { Items = [enriched] }, initialObservation.AddMinutes(1), default);
        await archive.WritePageAsync(enrichedJob, page with { Items = [enriched] }, initialObservation.AddMinutes(1), default);
        var reordered = enriched with { Emoticons = [creatorEmoticon with { }, publicEmoticon with { }] };
        await archive.WritePageAsync(Job(STREAMER, false), page with { Items = [reordered] }, initialObservation.AddMinutes(2), default);
        Assert.Equal(2, await versions.CountDocumentsAsync(row => row.Comment.Rpid == root.Rpid));

        var updatedByOldWorker = root with { Likes = 2 };
        await archive.WritePageAsync(Job(STREAMER, false), page with { Items = [updatedByOldWorker] }, initialObservation.AddMinutes(3), default);
        var updated = Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Items);
        Assert.Equal(2, updated.Likes);
        Assert.Equal(root.Text, updated.Text);
        Assert.Equal(new[] { creatorEmoticon, publicEmoticon }, updated.Emoticons);

        await archive.WritePageAsync(Job(STREAMER, false), page with { Items = [updatedByOldWorker with { Emoticons = [] }] },
            initialObservation.AddMinutes(4), default);
        var cleared = Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Items);
        Assert.Empty(cleared.Emoticons!);
        Assert.Equal(4, await versions.CountDocumentsAsync(row => row.Comment.Rpid == root.Rpid));
    }

    [MongoHttpFact]
    public async Task CoverageSeparatesZeroPartialAndUnavailableAndRevocationProtectsDirectLinks()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var reader = await fixture.CreateUserAsync("video-comments@example.test");
        var streamer = new Streamer { Uid = 41, RoomId = 42 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var url = $"/api/archives/streamers/{streamer.Id}/videos/{BVID}/comments";
        var job = Job(streamer.Id, false);
        var permissionUrl = $"/api/admin/users/{reader.Id}/permissions";
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, permissionUrl,
            new[] { PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE });
        grant.EnsureSuccessStatusCode();
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(reader.Email, HttpServerFixture.USER_PASSWORD);

        Assert.Equal("NotCollected", (await browser.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Coverage);
        job.CollectionStartedAtUtc = DateTime.UtcNow;
        await jobs.InsertOneAsync(job);
        Assert.Equal("Partial", (await browser.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Coverage);
        await jobs.UpdateOneAsync(row => row.Id == job.Id, Builders<PlatformCollectionJob>.Update.Set(row => row.State, "Unavailable"));
        Assert.Equal("Unavailable", (await browser.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Coverage);
        await jobs.UpdateOneAsync(row => row.Id == job.Id, Builders<PlatformCollectionJob>.Update.Set(row => row.State, "Completed").Set(row => row.IsActive, false));
        var empty = await browser.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url);
        Assert.Equal("Complete", empty!.Coverage);
        Assert.Equal(0, empty.ArchivedCount);

        var threads = fixture.Context.Collection<PlatformCommentThread>(PlatformCommentThread.COLLECTION);
        var oldFloor = new PlatformCommentThread { StreamerId = streamer.Id, Aid = "17", Rpid = "11", ReplyCount = 3 };
        await threads.InsertOneAsync(oldFloor);
        Assert.Equal("Partial", (await browser.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Coverage);
        await threads.UpdateOneAsync(row => row.Id == oldFloor.Id, Builders<PlatformCommentThread>.Update
            .Set(row => row.LastCheckedAtUtc, DateTime.UtcNow).Set(row => row.ScannedReplyCount, 3));
        Assert.Equal("Complete", (await browser.Client.GetFromJsonAsync<ArchiveVideoCommentPage>(url))!.Coverage);
        using var revoke = await fixture.Admin.SendAsync(HttpMethod.Put, permissionUrl, new[] { PermissionIds.VIEW_ARCHIVE_SNAPSHOTS });
        revoke.EnsureSuccessStatusCode();
        using var direct = await browser.Client.GetAsync(url + "?rootRpid=11");
        Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
    }

    private static PlatformCollectionJob Job(string streamerId, bool reply) => new()
    {
        StreamerId = streamerId, Bvid = BVID, Aid = "17", VideoTitle = "投稿名字",
        DirectoryJobId = "directory", StatisticsBatchId = "batch",
        Kind = reply ? PlatformCollectionAssignment.VIDEO_REPLIES : PlatformCollectionAssignment.VIDEO_COMMENTS
    };
}
