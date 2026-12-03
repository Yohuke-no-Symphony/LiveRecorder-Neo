using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证共享采集任务视图的最小授权和历史清理边界。</summary>
public sealed class CollectionTaskProjectionHttpTests
{
    private const string COLLECTION = "/api/collection/tasks";
    private const string ADMIN = "/api/admin/worker-tasks";

    [MongoHttpFact]
    public async Task CollectionScopeCanOnlyReadSafePlatformAndSessionMedalSummaries()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await StartAsync(fixture);
        var target = new Streamer { RoomId = 123, Uid = 45, Name = "公开主播名" };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(target);
        var session = new BroadcastSession { StreamerId = target.Id, Title = "private-recording-title" };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        var account = await fixture.CreateUserAsync("collection-tasks-reader@example.test");
        using var member = fixture.NewBrowser();
        await member.LoginAsync(account.Email, HttpServerFixture.USER_PASSWORD);
        using (var denied = await member.Client.GetAsync(COLLECTION))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using (var granted = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{account.Id}/permissions",
                   new[] { PermissionIds.MANAGE_ARCHIVE_COLLECTION }))
        {
            granted.EnsureSuccessStatusCode();
        }
        var now = DateTime.UtcNow;
        var followers = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var knownError = new PlatformCollectionJob
        {
            StreamerId = target.Id, Kind = "Followers", State = "Unavailable", Error = "AccountUnavailable", IsActive = false,
            CreatedAtUtc = now.AddMinutes(-3), CollectionStartedAtUtc = now.AddMinutes(-2), FinishedAtUtc = now.AddMinutes(-1),
            LeaseTokenHash = "private-follower-lease", AccountId = "private-follower-account"
        };
        await followers.InsertManyAsync([knownError, new()
        {
            StreamerId = target.Id, Kind = "Followers", State = "Failed", IsActive = false, Error = "private-unknown-error",
            CreatedAtUtc = now.AddMinutes(-4), FinishedAtUtc = now.AddMinutes(-3)
        }]);
        var medal = new AudienceMedalJob
        {
            Kind = "Session", State = "Completed", OwnerId = account.Id, SessionId = session.Id, SessionTitle = session.Title,
            FinishedAtUtc = now.AddSeconds(-10), AccountId = "private-medal-account"
        };
        await fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION).InsertManyAsync([
            medal, new() { Kind = "Report", OwnerId = account.Id, ReportId = "private-report" }, new() { Kind = "Scheduled" }, new() { Kind = "All" }
        ]);
        await fixture.Context.Collection<MediaJob>("jobs").InsertOneAsync(new() { Id = "my-media", OwnerId = account.Id });

        using var response = await member.Client.GetAsync(COLLECTION);
        response.EnsureSuccessStatusCode();
        Assert.DoesNotContain("private-", await response.Content.ReadAsStringAsync());
        var page = (await response.Content.ReadFromJsonAsync<TaskHistoryPage>())!;
        Assert.Equal(3, page.Total);
        Assert.All(page.Items, item =>
        {
            Assert.Equal(target.Name, item.Title);
            Assert.False(item.CanDelete);
            Assert.False(item.CanCancel);
            Assert.False(item.CanResume);
            Assert.False(item.CanRetry);
            Assert.Empty(item.SessionId);
        });
        var failed = Assert.Single(page.Items, item => item.Id == knownError.Id);
        Assert.Equal("Failed", failed.State);
        Assert.Equal("Legacy", failed.Origin);
        Assert.Equal("AccountUnavailable", failed.Error);
        Assert.Equal("AccountUnavailable", Assert.Single(failed.Stages, stage => stage.Id == "CollectingFollowers").Error);
        Assert.Equal("User", Assert.Single(page.Items, item => item.Id == medal.Id).Origin);
        var medalUrl = $"{COLLECTION}/audienceMedal/{medal.Id}";
        var detail = (await member.Client.GetFromJsonAsync<BackgroundTaskSummary>(medalUrl))!;
        Assert.Equal(target.Name, detail.Title);
        Assert.Null(detail.OperationsReportId);

        using var otherKind = await member.Client.GetAsync(COLLECTION + "/media/my-media");
        Assert.Equal(HttpStatusCode.NotFound, otherKind.StatusCode);
        using var workerTasks = await member.Client.GetAsync(ADMIN + "?kind=platformCollection");
        Assert.Equal(HttpStatusCode.Forbidden, workerTasks.StatusCode);
        using var revoked = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{account.Id}/permissions", Array.Empty<string>());
        revoked.EnsureSuccessStatusCode();
        using var deniedDetail = await member.Client.GetAsync(medalUrl);
        Assert.Equal(HttpStatusCode.Forbidden, deniedDetail.StatusCode);
    }

    [MongoHttpFact]
    public async Task PendingStatisticsAreActiveUntilCancelledAndDismissalDoesNotDeletePublishedData()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await StartAsync(fixture);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).UtcDateTime;
        var directory = new PlatformCollectionJob
        {
            Kind = "VideoDirectory", State = "Completed", IsActive = false, DirectoryComplete = true, ItemCount = 2,
            CreatedAtUtc = now.AddMinutes(-3), PublishedAtUtc = now.AddMinutes(-2), FinishedAtUtc = now.AddMinutes(-2)
        };
        var legacy = new PlatformCollectionJob
        {
            Kind = "VideoDirectory", State = "Completed", IsActive = false, DirectoryComplete = true, ItemCount = 2,
            CreatedAtUtc = now.AddHours(-2), FinishedAtUtc = now.AddHours(-1)
        };
        await jobs.InsertManyAsync([directory, legacy]);
        var collectionPath = $"{COLLECTION}/platformCollection/{directory.Id}";
        var pending = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(collectionPath))!;
        Assert.Equal("Queued", pending.State);
        Assert.Equal("Waiting", pending.Stages[^1].State);
        Assert.Null(pending.FinishedAtUtc);
        Assert.False(pending.CanDelete);

        await jobs.UpdateOneAsync(row => row.Id == directory.Id, Builders<PlatformCollectionJob>.Update
            .Set(row => row.LastStatisticsBatchId, "current").Set(row => row.StatisticsScheduledAtUtc, now.AddMinutes(-1)));
        await jobs.InsertOneAsync(new()
        {
            Id = "current:video", Kind = "VideoStatistics", DirectoryJobId = directory.Id, StatisticsBatchId = "current",
            State = "Cancelled", IsActive = false, FinishedAtUtc = now, CreatedAtUtc = now.AddMinutes(-1)
        });
        var result = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>($"{ADMIN}/platformCollection/{directory.Id}"))!;
        Assert.Equal("Cancelled", result.State);
        Assert.Equal(now, result.FinishedAtUtc);
        Assert.Equal("Cancelled", result.Stages[^1].State);
        Assert.True(result.CanDelete);

        var page = (await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryPage>(COLLECTION + "?kind=platformCollection&limit=1"))!;
        Assert.Equal(2, page.Total);
        Assert.Equal(directory.Id, Assert.Single(page.Items).Id);
        Assert.False(Assert.Single(page.Items).CanDelete);
        var next = (await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryPage>(COLLECTION + "?kind=platformCollection&limit=1&cursor=" +
            Uri.EscapeDataString(page.NextCursor!)))!;
        Assert.Equal(legacy.Id, Assert.Single(next.Items).Id);
        Assert.Equal("Skipped", Assert.Single(next.Items).Stages[^1].State);

        var preview = (await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryClearPreview>(ADMIN + "/clear-completed/preview?kind=platformCollection"))!;
        Assert.Equal(1, preview.Count);
        using var dismissed = await fixture.Admin.SendAsync(HttpMethod.Delete, $"{ADMIN}/platformCollection/{directory.Id}",
            new TaskHistoryDeleteRequest(result.Attempt, now, result.State));
        Assert.Equal(HttpStatusCode.NoContent, dismissed.StatusCode);
        using var gone = await fixture.Admin.Client.GetAsync(collectionPath);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.True(await jobs.Find(row => row.Id == directory.Id).AnyAsync());
        Assert.True(await jobs.Find(row => row.DirectoryJobId == directory.Id).AnyAsync());
    }

    private static async Task StartAsync(HttpServerFixture fixture)
    {
        await fixture.InstallAsync();
        foreach (var worker in fixture.App.Services.GetServices<IHostedService>()
                     .Where(worker => worker is PlatformCollector or AudienceGuardCollector or AudienceMedalCollector))
        {
            await worker.StopAsync(default);
        }
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
    }
}
