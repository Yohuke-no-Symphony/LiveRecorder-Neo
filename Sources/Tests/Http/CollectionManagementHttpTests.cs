using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证独立采集管理授权、策略写入和最小返回字段。</summary>
public sealed class CollectionManagementHttpTests
{
    [MongoHttpFact]
    public async Task CollectionManagerControlsRecordingAndPlatformSeparatelyWithoutBroaderAccess()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        await fixture.App.Services.GetServices<IHostedService>().OfType<RecordingSupervisor>().Single().StopAsync(CancellationToken.None);
        var target = new Streamer { RoomId = 12345, Uid = 321, Name = "采集目标", State = "Waiting", Enabled = false,
            AvatarRelativePath = "target.png", DirectoryName = "internal-directory", DataCollectionEnabled = true };
        await File.WriteAllBytesAsync(Path.Combine(fixture.StoragePath, "target.png"), [1, 2, 3]);
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        await streamers.InsertOneAsync(target);
        var manager = await ManagerAsync(fixture);

        var list = await manager.Client.GetFromJsonAsync<JsonArray>("/api/collection/targets");
        var row = Assert.Single(list!)!.AsObject();
        Assert.Equal(target.Id, row["id"]!.GetValue<string>());
        Assert.True(row["dataCollectionEnabled"]!.GetValue<bool>());
        Assert.False(row.ContainsKey("directoryName"));
        Assert.False(row.ContainsKey("avatarRelativePath"));
        using var avatar = await manager.Client.GetAsync($"/api/streamers/{target.Id}/avatar");
        Assert.Equal(HttpStatusCode.OK, avatar.StatusCode);
        using var canAdd = await manager.SendAsync(HttpMethod.Post, "/api/streamers", new { roomId = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, canAdd.StatusCode);
        using var mode = await manager.SendAsync(HttpMethod.Put, $"/api/streamers/{target.Id}", new { enabled = false, captureMode = "DataOnly" });
        Assert.Equal(HttpStatusCode.OK, mode.StatusCode);
        using var removed = await manager.SendAsync(HttpMethod.Delete, $"/api/streamers/{target.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var stored = await streamers.Find(value => value.Id == target.Id).SingleAsync();
        Assert.Equal(RecordingCaptureMode.DataOnly, stored.CaptureMode);
        Assert.False(stored.IsMonitored);
        Assert.True(stored.DataCollectionEnabled);
        using var platformOff = await manager.SendAsync(HttpMethod.Put, $"/api/archives/streamers/{target.Id}/collection", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, platformOff.StatusCode);
        stored = await streamers.Find(value => value.Id == target.Id).SingleAsync();
        Assert.False(stored.IsMonitored);
        Assert.False(stored.DataCollectionEnabled);

        foreach (var path in new[] { "/api/streamers", "/api/settings", "/api/admin/bilibili/accounts", "/api/transcoding/workers",
                     $"/api/archives/streamers/{target.Id}/snapshots?kind=guards" })
        {
            using var denied = await manager.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using var anonymous = await fixture.NewBrowser().Client.GetAsync("/api/collection/settings");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [MongoHttpFact]
    public async Task AutomaticCollectionTaskIsReadOnlyAndDirectLinksRequireCurrentPermission()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var manager = await ManagerAsync(fixture);
        var streamer = new Streamer { Name = "定时主播", RoomId = 879, Uid = 467, DataCollectionEnabled = false };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var job = new PlatformCollectionJob
        {
            StreamerId = streamer.Id, StreamerUid = "467", Kind = "Followers", State = "Queued",
            DueAtUtc = DateTime.UtcNow, Provenance = TaskProvenance.Automatic(), WorkerCredentialHash = "test-private-token"
        };
        await fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION).InsertOneAsync(job);
        const string LIST = "/api/collection/tasks";
        var detailPath = $"{LIST}/platformCollection/{job.Id}";
        var list = await manager.Client.GetFromJsonAsync<JsonObject>($"{LIST}?type=CollectFollowers&origin=Automatic");
        var listed = Assert.Single(list!["items"]!.AsArray())!.AsObject();
        Assert.Equal(job.Id, listed["id"]!.GetValue<string>());
        using var detail = await manager.Client.GetAsync(detailPath);
        detail.EnsureSuccessStatusCode();
        var body = await detail.Content.ReadAsStringAsync();
        Assert.DoesNotContain("test-private-token", body);
        Assert.Contains("CollectingFollowers", body);
        var projected = JsonNode.Parse(body)!;
        Assert.False(projected["canDelete"]!.GetValue<bool>());
        using var other = await manager.Client.GetAsync($"{LIST}/media/{job.Id}");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);

        var user = await fixture.Context.Collection<UserAccount>("users").Find(row => row.Email == "collection-manager@example.test").SingleAsync();
        using var revoked = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/permissions", Array.Empty<string>());
        revoked.EnsureSuccessStatusCode();
        using var deniedList = await manager.Client.GetAsync(LIST);
        using var deniedDetail = await manager.Client.GetAsync(detailPath);
        Assert.Equal(HttpStatusCode.Forbidden, deniedList.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedDetail.StatusCode);
    }

    [MongoHttpFact]
    public async Task SettingsAndTaskOptionsOnlyExposeAuthorizedCollectionData()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var manager = await ManagerAsync(fixture);
        var store = fixture.App.Services.GetRequiredService<ISettingsStore>();
        var before = await store.GetAsync();
        var scheduleContext = (await manager.Client.GetFromJsonAsync<JsonObject>("/api/collection/schedule-context"))!;
        Assert.Equal(new[] { "defaultLiveDataEnabled", "timeZone" }, scheduleContext.Select(pair => pair.Key).Order());
        Assert.Equal(before.TimeZone, scheduleContext["timeZone"]!.GetValue<string>());
        Assert.Equal(before.RecordDanmu, scheduleContext["defaultLiveDataEnabled"]!.GetValue<bool>());
        Assert.Equal("0 0 * * *", before.EffectiveDataCollection().FollowerCron);
        Assert.False(before.EffectiveDataCollection().ParallelCollectionEnabled);
        Assert.Null(before.EffectiveDataCollection().RateLimitRetryMinutes);
        Assert.Empty(before.EffectiveDataCollection().CollectionAccountIds);
        var collectionAccount = new BilibiliAccount { Uid = 561, UserName = "采集账号" };
        await fixture.Context.Collection<BilibiliAccount>("bilibili_accounts").InsertOneAsync(collectionAccount);
        var partial = before.EffectiveDataCollection() with
        {
            RequestIntervalSeconds = 2.5, VideosEnabled = true, FollowerCron = "*/15 8-16 * * 1-5",
            ParallelCollectionEnabled = true, RateLimitRetryMinutes = 3, CollectionAccountIds = [collectionAccount.Id]
        };
        void AssertSavedSettings(PlatformCollectionSettings? settings)
        {
            Assert.NotNull(settings);
            Assert.Equal(partial.CollectionAccountIds, settings.CollectionAccountIds);
            Assert.Equal(partial, settings with { CollectionAccountIds = partial.CollectionAccountIds });
        }

        using var saved = await manager.SendAsync(HttpMethod.Put, "/api/collection/settings", partial);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        AssertSavedSettings(await saved.Content.ReadFromJsonAsync<PlatformCollectionSettings>());
        AssertSavedSettings(await manager.Client.GetFromJsonAsync<PlatformCollectionSettings>("/api/collection/settings"));
        var updated = await store.GetAsync();
        Assert.Equal(before.SessionGraceMinutes, updated.SessionGraceMinutes);
        Assert.Equal(partial.ToLegacyMedals(), updated.AudienceMedals);
        using var invalid = await manager.SendAsync(HttpMethod.Put, "/api/collection/settings", partial with { RequestIntervalSeconds = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var invalidCron = await manager.SendAsync(HttpMethod.Put, "/api/collection/settings", partial with { VideoCron = "60 99 * * *" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidCron.StatusCode);
        using var invalidRetry = await manager.SendAsync(HttpMethod.Put, "/api/collection/settings", partial with { RateLimitRetryMinutes = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalidRetry.StatusCode);
        AssertSavedSettings((await store.GetAsync()).EffectiveDataCollection());

        var workers = fixture.Context.Collection<TranscodeWorker>("transcodeWorkers");
        await workers.InsertOneAsync(new() { Kind = "Analytics", Name = "分析节点", SecretHash = "opaque" });
        await workers.InsertOneAsync(new() { Kind = "Recording", Name = "录像节点", SecretHash = "other" });
        var options = await manager.Client.GetFromJsonAsync<JsonArray>("/api/collection/workers");
        var worker = Assert.Single(options!)!.AsObject();
        Assert.Equal("分析节点", worker["name"]!.GetValue<string>());
        Assert.Equal(new[] { "capabilities", "id", "isOnline", "name" }, worker.Select(field => field.Key).Order().ToArray());
        using var accounts = await manager.Client.GetAsync("/api/collection/accounts");
        Assert.Equal(HttpStatusCode.OK, accounts.StatusCode);

        var jobs = fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        var all = new AudienceMedalJob { Kind = "All", State = "Completed" };
        var report = new AudienceMedalJob { Kind = "Report", State = "Completed", ReportId = "private-report" };
        await jobs.InsertManyAsync([all, report]);
        using var current = await manager.Client.GetAsync("/api/collection/audience-medals/jobs/current");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        var detail = await current.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(all.Id, detail!["job"]!["id"]!.GetValue<string>());
        using var privateJob = await manager.Client.GetAsync($"/api/collection/audience-medals/jobs/{report.Id}");
        Assert.Equal(HttpStatusCode.NotFound, privateJob.StatusCode);
        using var legacyJobs = await manager.Client.GetAsync("/api/settings/audience-medals/jobs/current");
        Assert.Equal(HttpStatusCode.Forbidden, legacyJobs.StatusCode);
    }

    private static async Task<HttpBrowser> ManagerAsync(HttpServerFixture fixture)
    {
        var user = await fixture.CreateUserAsync("collection-manager@example.test");
        using var granted = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/permissions",
            new[] { PermissionIds.MANAGE_ARCHIVE_COLLECTION });
        granted.EnsureSuccessStatusCode();
        var browser = fixture.NewBrowser();
        await browser.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        return browser;
    }
}
