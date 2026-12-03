using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Storage;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证直播档案目录、媒体隔离及对原始数据的独立授权。</summary>
public sealed class SessionArchiveHttpTests
{
    private const string ARCHIVES = "/api/live-archives";

    [MongoHttpFact]
    public async Task ArchiveCoverRemainsAfterRecordingCleanupAndIsAvailableWithArchivePermission()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = new Streamer { RoomId = 21819, Name = "封面保留验证" };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = await SeedAsync(fixture, streamer, SessionMediaState.Available, SessionArchiveState.Available);
        var cover = Path.Combine(session.DirectoryPath, "直播封面.png");
        var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a6xQAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(Path.Combine(fixture.StoragePath, cover), image);
        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(row => row.Id == session.Id,
            Builders<BroadcastSession>.Update.Set(row => row.CoverRelativePath, cover).Set(row => row.Title, "[直播] 封面测试"));
        var segment = new RecordingSegment { SessionId = session.Id, RelativePath = "recording.flv", DurationMs = 3000, CommittedBytes = 128, IsClosed = true };
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(segment);
        var recording = Path.Combine(fixture.StoragePath, session.DirectoryPath, segment.RelativePath);
        await File.WriteAllBytesAsync(recording, new byte[128]);

        var trash = fixture.App.Services.GetRequiredService<SessionTrashService>();
        await trash.TrashAsync(session.Id, "owner");
        var entry = await fixture.Context.Collection<TrashEntry>("trash").Find(row => row.EntityId == session.Id).SingleAsync();
        await trash.PurgeAsync(entry);
        Assert.False(File.Exists(recording));
        Assert.True(File.Exists(Path.Combine(fixture.StoragePath, cover)));

        var account = await fixture.CreateUserAsync("archive-cover-viewer@example.test");
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(account.Email, HttpServerFixture.USER_PASSWORD);
        var coverPath = $"{ARCHIVES}/{session.Id}/cover";
        using var restrict = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{account.Id}/permissions", Array.Empty<string>());
        restrict.EnsureSuccessStatusCode();
        using var denied = await browser.Client.GetAsync(coverPath);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{account.Id}/permissions",
            new[] { PermissionIds.VIEW_LIVE_ARCHIVES });
        grant.EnsureSuccessStatusCode();

        using var response = await browser.Client.GetAsync(coverPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(image, await response.Content.ReadAsByteArrayAsync());
        var results = await browser.Client.GetFromJsonAsync<JsonArray>($"{ARCHIVES}?streamerId={streamer.Id}&search=%5B直播%5D");
        Assert.Equal(session.Id, Assert.Single(results!)!["id"]!.GetValue<string>());
        Assert.Empty((await browser.Client.GetFromJsonAsync<JsonArray>($"{ARCHIVES}?streamerId={streamer.Id}&search=missing"))!);
    }

    [MongoHttpFact]
    public async Task ExpiredMediaDisappearsFromLibraryWhileFullArchiveAndStableAnalyticsRemain()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);

        var streamer = new Streamer { RoomId = 21819, Name = "资料保留验证" };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var completed = await SeedAsync(fixture, streamer, SessionMediaState.Available, SessionArchiveState.Available);
        var dataOnly = await SeedAsync(fixture, streamer, SessionMediaState.None, SessionArchiveState.Available);
        var missing = await SeedAsync(fixture, streamer, SessionMediaState.Purged, SessionArchiveState.Missing);
        var segment = new RecordingSegment
        {
            SessionId = completed.Id, RelativePath = "recording.flv", DurationMs = 3000, CommittedBytes = 128, IsClosed = true
        };
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(segment);
        await File.WriteAllBytesAsync(Path.Combine(fixture.StoragePath, completed.DirectoryPath, segment.RelativePath), new byte[128]);

        var browser = fixture.Admin.Client;
        var oldPath = $"/api/sessions/{completed.Id}";
        var archivePath = $"{ARCHIVES}/{completed.Id}";
        var downloadPath = $"{oldPath}/segments/{segment.Id}/download";
        using (var before = await browser.GetAsync(downloadPath))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }
        var beforeAnalytics = (await browser.GetFromJsonAsync<AnalyticsReport>(archivePath + "/analytics"))!;
        Assert.Equal(1, beforeAnalytics.DanmuCount);

        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(session => session.Id == completed.Id,
            Builders<BroadcastSession>.Update.Set(session => session.MediaState, SessionMediaState.Purged)
                .Set(session => session.ArchiveAnalysisDurationMs, 3000));

        foreach (var path in new[] { oldPath, downloadPath, oldPath + "/cover", oldPath + "/events/snapshot" })
        {
            using var response = await browser.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.Empty((await browser.GetFromJsonAsync<JsonArray>("/api/sessions"))!);
        var archives = (await browser.GetFromJsonAsync<JsonArray>($"{ARCHIVES}?roomId={streamer.RoomId}&take=2"))!;
        Assert.Equal(2, archives.Count);
        var remaining = (await browser.GetFromJsonAsync<JsonArray>($"{ARCHIVES}?roomId={streamer.RoomId}&before={archives[1]!["id"]!.GetValue<string>()}"))!;
        Assert.Single(remaining);
        Assert.Equal(new[] { completed.Id, dataOnly.Id, missing.Id }.Order(), archives.Concat(remaining).Select(row => row!["id"]!.GetValue<string>()).Order());
        Assert.Equal("Missing", (await browser.GetFromJsonAsync<JsonObject>($"{ARCHIVES}/{missing.Id}"))!["archiveState"]!.GetValue<string>());
        using (var missingEvents = await browser.GetAsync($"{ARCHIVES}/{missing.Id}/events"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingEvents.StatusCode);
        }

        var detail = (await browser.GetFromJsonAsync<JsonObject>(archivePath))!;
        Assert.Equal("Purged", detail["mediaState"]!.GetValue<string>());
        Assert.Equal(6000, detail["durationMs"]!.GetValue<double>());
        Assert.Equal(3000, detail["analysisDurationMs"]!.GetValue<double>());
        var first = (await browser.GetFromJsonAsync<EventPage>(archivePath + "/events?kind=Danmu&limit=1"))!;
        Assert.Equal("录像期间", Assert.Single(first.Items).Text);
        Assert.NotNull(first.NextCursor);
        var second = (await browser.GetFromJsonAsync<EventPage>(archivePath + $"/events?kind=Danmu&limit=1&cursor={first.NextCursor}"))!;
        Assert.Equal("录像结束后", Assert.Single(second.Items).Text);
        var afterAnalytics = (await browser.GetFromJsonAsync<AnalyticsReport>(oldPath + "/analytics"))!;
        Assert.Equal(beforeAnalytics.DanmuCount, afterAnalytics.DanmuCount);
        Assert.Equal(beforeAnalytics.SourceFingerprint, afterAnalytics.SourceFingerprint);
    }

    [MongoHttpFact]
    public async Task ViewingRawEventsAndPurgeRequireTheirOwnPermissions()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = new Streamer { RoomId = 21819 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = await SeedAsync(fixture, streamer, SessionMediaState.Available, SessionArchiveState.Available);
        var account = await fixture.CreateUserAsync("independent-live-archives@example.test");
        var browser = fixture.NewBrowser();
        await browser.LoginAsync(account.Email, HttpServerFixture.USER_PASSWORD);

        async Task GrantAsync(params string[] permissions)
        {
            using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{account.Id}/permissions", permissions);
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        }

        var oldPath = $"/api/sessions/{session.Id}";
        var archivePath = $"{ARCHIVES}/{session.Id}";
        await GrantAsync(PermissionIds.VIEW_RECORDINGS, PermissionIds.DOWNLOAD_RECORDINGS, PermissionIds.PURGE_LIVE_ARCHIVES);
        using (var media = await browser.Client.GetAsync(oldPath))
        {
            Assert.Equal(HttpStatusCode.OK, media.StatusCode);
        }
        using (var archive = await browser.Client.GetAsync(archivePath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, archive.StatusCode);
        }
        using (var delete = await browser.SendAsync(HttpMethod.Delete, archivePath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        }

        await GrantAsync(PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.VIEW_ANALYTICS, PermissionIds.VIEW_OPERATIONS_ANALYTICS);
        using (var archive = await browser.Client.GetAsync(archivePath + "/events"))
        {
            Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        }
        using (var media = await browser.Client.GetAsync(oldPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, media.StatusCode);
        }
        using (var exported = await browser.Client.GetAsync(archivePath + "/analytics/export"))
        {
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        }
        using (var list = await browser.Client.GetAsync("/api/operations-analytics/reports"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        }
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        using (var generate = await browser.SendAsync(HttpMethod.Post, "/api/operations-analytics/reports",
                   new { roomIds = new[] { streamer.RoomId.ToString() }, startDate = day, endDate = day }))
        {
            Assert.Equal(HttpStatusCode.Accepted, generate.StatusCode);
        }

        await GrantAsync(PermissionIds.VIEW_LIVE_ARCHIVES);
        using (var streamers = await browser.Client.GetAsync(ARCHIVES + "/streamers"))
        {
            Assert.Equal(HttpStatusCode.OK, streamers.StatusCode);
        }
        using (var events = await browser.Client.GetAsync(archivePath + "/events"))
        {
            Assert.Equal(HttpStatusCode.OK, events.StatusCode);
        }
    }

    [MongoHttpFact]
    public async Task TrashingArchiveBlocksConditionalEventsAndRestoresWithoutChangingVideo()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = new Streamer { RoomId = 21819 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = await SeedAsync(fixture, streamer, SessionMediaState.Available, SessionArchiveState.Available);
        var segment = new RecordingSegment
        {
            SessionId = session.Id, RelativePath = "recording.flv", DurationMs = 3000, CommittedBytes = 128, IsClosed = true
        };
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(segment);
        await File.WriteAllBytesAsync(Path.Combine(fixture.StoragePath, session.DirectoryPath, segment.RelativePath), new byte[128]);
        var recording = $"/api/sessions/{session.Id}";
        var archive = $"{ARCHIVES}/{session.Id}";
        var snapshot = recording + "/events/snapshot";
        using var original = await fixture.Admin.Client.GetAsync(snapshot);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.NotNull(original.Headers.ETag);
        using var deleted = await fixture.Admin.SendAsync(HttpMethod.Delete, archive);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var repeat = await fixture.Admin.SendAsync(HttpMethod.Delete, archive);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);

        using var conditional = new HttpRequestMessage(HttpMethod.Get, snapshot);
        conditional.Headers.IfNoneMatch.Add(original.Headers.ETag);
        using var stale = await fixture.Admin.Client.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Null(stale.Headers.ETag);
        using var events = await fixture.Admin.Client.GetAsync(archive + "/events");
        Assert.Equal(HttpStatusCode.NotFound, events.StatusCode);
        using var media = await fixture.Admin.Client.GetAsync($"{recording}/segments/{segment.Id}/download");
        Assert.Equal(HttpStatusCode.OK, media.StatusCode);

        var file = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕", "事件.jsonl");
        Assert.True(File.Exists(file));
        var archived = Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<List<TrashEntry>>("/api/admin/trash"))!,
            row => row.Kind == SessionArchiveTrashService.KIND);
        Assert.Equal(session.Id, archived.SessionId);
        using var restore = await fixture.Admin.SendAsync(HttpMethod.Post, $"/api/admin/trash/{archived.Id}/restore");
        restore.EnsureSuccessStatusCode();
        using var restored = await fixture.Admin.Client.GetAsync(archive + "/events");
        restored.EnsureSuccessStatusCode();

        var dataOnly = await SeedAsync(fixture, streamer, SessionMediaState.None, SessionArchiveState.Missing);
        var active = await SeedAsync(fixture, streamer, SessionMediaState.None, SessionArchiveState.Available);
        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(s => s.Id == active.Id,
            Builders<BroadcastSession>.Update.Set(s => s.EndedAtUtc, null).Set(s => s.State, "Recording"));
        using var batch = await fixture.Admin.SendAsync(HttpMethod.Post, ARCHIVES + "/trash",
            new { SessionIds = new[] { session.Id, dataOnly.Id, active.Id, dataOnly.Id } });
        batch.EnsureSuccessStatusCode();
        var rows = (await batch.Content.ReadFromJsonAsync<JsonArray>())!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(2, rows.Count(row => row!["success"]!.GetValue<bool>()));
        var entries = (await fixture.Admin.Client.GetFromJsonAsync<List<TrashEntry>>("/api/admin/trash"))!;
        var missingEntry = Assert.Single(entries, row => row.SessionId == dataOnly.Id);
        using var restoredMissing = await fixture.Admin.SendAsync(HttpMethod.Post, $"/api/admin/trash/{missingEntry.Id}/restore");
        restoredMissing.EnsureSuccessStatusCode();
        var missingDetail = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>($"{ARCHIVES}/{dataOnly.Id}");
        Assert.Equal("Missing", missingDetail!["archiveState"]!.GetValue<string>());
        var purgeEntry = Assert.Single(entries, row => row.SessionId == session.Id);
        using var cleaned = await fixture.Admin.SendAsync(HttpMethod.Delete, $"/api/admin/trash/{purgeEntry.Id}");
        cleaned.EnsureSuccessStatusCode();
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(fixture.StoragePath, session.DirectoryPath, segment.RelativePath)));
    }

    /// <summary>回收、查看回收条目、恢复和彻底清除均校验档案管理权限。</summary>
    [MongoHttpFact]
    public async Task ArchiveTrashIsScopedToArchiveManagers()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = new Streamer { RoomId = 21819 };
        var session = await SeedAsync(fixture, streamer, SessionMediaState.None, SessionArchiveState.Available);
        using var delete = await fixture.Admin.SendAsync(HttpMethod.Delete, $"{ARCHIVES}/{session.Id}");
        delete.EnsureSuccessStatusCode();
        var archiveEntry = Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<List<TrashEntry>>("/api/admin/trash"))!);
        var member = await fixture.CreateUserAsync("archive-trash-manager@example.test");
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(member.Email, HttpServerFixture.USER_PASSWORD);
        async Task GrantAsync(params string[] permissions)
        {
            using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{member.Id}/permissions", permissions);
            grant.EnsureSuccessStatusCode();
        }
        await GrantAsync(PermissionIds.PURGE_LIVE_ARCHIVES);
        using var listing = await browser.Client.GetAsync("/api/admin/trash");
        Assert.Equal(HttpStatusCode.Forbidden, listing.StatusCode);
        await GrantAsync(PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.MANAGE_RECORDINGS, PermissionIds.PURGE_RECORDINGS);
        Assert.Empty((await browser.Client.GetFromJsonAsync<List<TrashEntry>>("/api/admin/trash"))!);
        using var batch = await browser.SendAsync(HttpMethod.Post, ARCHIVES + "/trash", new { SessionIds = new[] { session.Id } });
        Assert.Equal(HttpStatusCode.Forbidden, batch.StatusCode);
        using var denied = await browser.SendAsync(HttpMethod.Post, $"/api/admin/trash/{archiveEntry.Id}/restore");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedPurge = await browser.SendAsync(HttpMethod.Delete, $"/api/admin/trash/{archiveEntry.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, deniedPurge.StatusCode);
        await GrantAsync(PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.PURGE_LIVE_ARCHIVES);
        Assert.Empty((await browser.Client.GetFromJsonAsync<List<TrashEntry>>("/api/trash"))!);
        Assert.Equal(archiveEntry.Id, Assert.Single((await browser.Client.GetFromJsonAsync<List<TrashEntry>>("/api/admin/trash"))!).Id);
        using var restored = await browser.SendAsync(HttpMethod.Post, $"/api/admin/trash/{archiveEntry.Id}/restore");
        restored.EnsureSuccessStatusCode();
    }

    /// <summary>仅冻结原始档案的 Agent 历史与分享随档案回收、恢复或彻底清理而变化。</summary>
    [MongoHttpFact]
    public async Task AgentHistoryAndShareUseEachSourcesArchiveDependency()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var login = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var owner = login["user"]!["id"]!.GetValue<string>();
        var streamer = new Streamer { RoomId = 21819 };
        var first = await SeedAsync(fixture, streamer, SessionMediaState.Available, SessionArchiveState.Available);
        var second = await SeedAsync(fixture, streamer, SessionMediaState.None, SessionArchiveState.Available);
        var archivePermission = new[] { PermissionIds.AGENT_USE, PermissionIds.VIEW_LIVE_ARCHIVES };
        var raw = new AgentConversation { OwnerId = owner, SourceSessionIds = [first.Id], RequiredPermissions = archivePermission, RawArchiveSessionIds = [first.Id] };
        var legacy = new AgentConversation { OwnerId = owner, SourceSessionIds = [first.Id], RequiredPermissions = archivePermission };
        var media = new AgentConversation { OwnerId = owner, SourceSessionIds = [first.Id], RequiredPermissions = [PermissionIds.VIEW_RECORDINGS] };
        var mixed = new AgentConversation { OwnerId = owner, SourceSessionIds = [first.Id, second.Id], RequiredPermissions = archivePermission, RawArchiveSessionIds = [second.Id] };
        var report = new AgentConversation { OwnerId = owner, SourceSessionIds = [first.Id], RequiredPermissions = archivePermission, RawArchiveSessionIds = [] };
        await fixture.Context.Collection<AgentConversation>("agent_conversations").InsertManyAsync([raw, legacy, media, mixed, report]);
        var share = new AgentConversationShare { OwnerId = owner, ConversationId = raw.Id, Token = Guid.NewGuid().ToString("N"), Revision = "1",
            SourceSessionIds = [first.Id], RawArchiveSessionIds = [first.Id], RequiredPermissions = archivePermission };
        await fixture.Context.Collection<AgentConversationShare>("agent_shares").InsertOneAsync(share);
        var trash = fixture.App.Services.GetRequiredService<SessionArchiveTrashService>();
        var entries = fixture.Context.Collection<TrashEntry>("trash");

        async Task CheckAsync(bool readable)
        {
            var result = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>("/api/agent/conversations");
            var items = result!["items"]!.AsArray();
            var ids = items.Where(item => !item!["accessRestricted"]!.GetValue<bool>()).Select(item => item!["id"]!.GetValue<string>()).ToHashSet();
            Assert.All(items.Where(item => item!["accessRestricted"]!.GetValue<bool>()), item => Assert.Empty(item!["title"]!.GetValue<string>()));
            Assert.Equal(readable, ids.Contains(raw.Id));
            Assert.Equal(readable, ids.Contains(legacy.Id));
            Assert.True(ids.IsSupersetOf([media.Id, mixed.Id, report.Id]));
            foreach (var path in new[] { "/api/agent/conversations/" + raw.Id, "/api/agent/share-links/" + share.Token })
            {
                using var response = await fixture.Admin.Client.GetAsync(path);
                Assert.Equal(readable ? HttpStatusCode.OK : HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        await trash.TrashAsync(first.Id, owner);
        await CheckAsync(false);
        await trash.RestoreAsync(await entries.Find(e => e.SessionId == first.Id).SingleAsync());
        await CheckAsync(true);
        await trash.TrashAsync(first.Id, owner);
        await trash.PurgeAsync(await entries.Find(e => e.SessionId == first.Id).SingleAsync());
        await CheckAsync(false);
    }

    /// <summary>旧会话缺少来源关系时，重放冻结的工具回执仍复核回执自身的原始档案。</summary>
    [MongoHttpFact]
    public async Task AgentCachedToolReceiptRechecksRawArchiveSource()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var login = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var owner = login["user"]!["id"]!.GetValue<string>();
        var session = await SeedAsync(fixture, new Streamer { RoomId = 21819 }, SessionMediaState.None, SessionArchiveState.Available);
        var conversations = fixture.Context.Collection<AgentConversation>("agent_conversations");
        var turns = fixture.Context.Collection<AgentTurn>("agent_turns");
        var chat = new AgentConversation { OwnerId = owner, WorkerId = "fixture-worker" };
        await conversations.InsertOneAsync(chat);
        const string TOKEN = "receipt-test-lease";
        var turn = new AgentTurn
        {
            OwnerId = owner, ConversationId = chat.Id, Attempt = 1, State = "Running", ScopeTracked = true,
            LeaseHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(TOKEN))), LeaseUntilUtc = DateTime.UtcNow.AddMinutes(15)
        };
        await turns.InsertOneAsync(turn);
        var tools = fixture.App.Services.GetRequiredService<AgentConversationStore>();
        var body = new JsonObject { ["name"] = "read_events", ["arguments"] = new JsonObject { ["sessionId"] = session.Id } };
        Task<object> ExecuteAsync() => tools.ToolAsync(chat.WorkerId!, turn.Id, 1, TOKEN, "cached", body, CancellationToken.None);
        await ExecuteAsync();
        var persisted = await conversations.Find(row => row.Id == chat.Id).SingleAsync();
        Assert.Equal(session.Id, Assert.Single(persisted.RawArchiveSessionIds!));
        Assert.Equal(session.Id, Assert.Single((await turns.Find(row => row.Id == turn.Id).SingleAsync()).RawArchiveSessionIds!));
        await conversations.UpdateOneAsync(row => row.Id == chat.Id, Builders<AgentConversation>.Update
            .Unset(row => row.RawArchiveSessionIds).Set(row => row.SourceSessionIds, []));
        var trash = fixture.App.Services.GetRequiredService<SessionArchiveTrashService>();
        await trash.TrashAsync(session.Id, owner);
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(ExecuteAsync)).StatusCode);
        var entry = await fixture.Context.Collection<TrashEntry>("trash").Find(row => row.SessionId == session.Id).SingleAsync();
        await trash.RestoreAsync(entry);
        await ExecuteAsync();
    }

    private static async Task<BroadcastSession> SeedAsync(HttpServerFixture fixture, Streamer streamer,
        SessionMediaState media, SessionArchiveState archive)
    {
        var start = DateTime.UtcNow.AddMinutes(-10);
        var session = new BroadcastSession
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, Title = "直播档案", DirectoryPath = Guid.NewGuid().ToString("N"),
            StartedAtUtc = start, EndedAtUtc = start.AddSeconds(6), State = "Completed", HasDanmu = true, MediaState = media,
            ArchiveState = archive, ArchiveDurationMs = 6000
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        if (archive == SessionArchiveState.Available)
        {
            await using var writer = new SessionEventWriter(Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕"));
            await writer.WriteAsync(new() { OffsetMs = 1000, Text = "录像期间", UserId = "1" });
            await writer.WriteAsync(new() { OffsetMs = 5000, Text = "录像结束后", UserId = "2" });
        }
        return session;
    }
}
