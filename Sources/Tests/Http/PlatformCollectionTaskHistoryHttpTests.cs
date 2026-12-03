using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证管理员任务页对平台任务的阶段、批次、筛选与权限处理。</summary>
public sealed class PlatformCollectionTaskHistoryHttpTests
{
    private const string TASKS = "/api/admin/worker-tasks";
    private static readonly DateTime CREATED = new(2026, 12, 3, 9, 30, 0, DateTimeKind.Utc);

    [MongoHttpFact]
    public async Task ListsFollowerAndGuardStagesInAdminListAndWorkerPreview()
    {
        await using var fixture = await FixtureAsync();
        var ownerId = (await fixture.Admin.RefreshCsrfAsync())["user"]!["id"]!.GetValue<string>();
        const string STREAMER = "task-history-platform-streamer";
        const string WORKER = "task-history-platform-worker";
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(new() { Id = STREAMER, Name = "采集主播" });
        await fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION).InsertOneAsync(new()
        {
            Id = "queued-followers", StreamerId = STREAMER, CreatedAtUtc = CREATED, Kind = PlatformCollectionAssignment.FOLLOWERS,
            WorkerId = WORKER, State = "Queued", CollectionStartedAtUtc = CREATED.AddSeconds(2), Error = "RateLimited",
            AccountId = "internal-collection-account", WorkerCredentialHash = "internal-collection-credential",
            LeaseTokenHash = "internal-collection-lease", Provenance = TaskProvenance.User(ownerId, "管理员")
        });
        await fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION).InsertOneAsync(new()
        {
            Id = "running-guards", StreamerId = STREAMER, CreatedAtUtc = CREATED, State = "Running",
            CollectionStartedAtUtc = CREATED.AddSeconds(3), MemberCount = 33, ExpectedCount = 35,
            CompletedPages = 1, TotalPages = 2, CollectionWaitReason = "WaitingForWorker", Provenance = TaskProvenance.Automatic()
        });
        await fixture.Context.Collection<AudienceGuardWork>("audience_guard_work").InsertOneAsync(new()
        {
            Id = "running-guards", WorkerId = WORKER, CredentialHash = "internal-collection-guard-auth",
            LeaseTokenHash = "internal-collection-guard-lease", NextPage = 2, TotalPages = 2
        });

        using var response = await fixture.Admin.Client.GetAsync(TASKS + "?kind=platformCollection&state=active");
        response.EnsureSuccessStatusCode();
        Assert.DoesNotContain("internal-collection-", await response.Content.ReadAsStringAsync());
        var page = (await response.Content.ReadFromJsonAsync<TaskHistoryPage>())!;
        Assert.Equal(2, page.Total);
        var follower = Assert.Single(page.Items, row => row.Type == "CollectFollowers");
        Assert.Equal(ownerId, follower.InitiatorUserId);
        Assert.Equal("User", follower.Origin);
        Assert.Equal("采集主播", follower.Title);
        Assert.Equal("Running", follower.State);
        Assert.Equal("Running", follower.Stages[1].State);
        Assert.Null(follower.Stages[1].Substate);
        Assert.False(follower.CanRetry);
        Assert.False(follower.CanCancel);
        var guard = Assert.Single(page.Items, row => row.Type == "CollectGuards");
        Assert.Equal("Automatic", guard.Origin);
        Assert.Equal(WORKER, guard.WorkerId);
        Assert.Equal("Running", guard.Stages[1].State);
        Assert.Null(guard.Stages[1].Substate);
        Assert.Equal(50, guard.Stages[1].Progress);
        Assert.Equal(33, Assert.Single(guard.Stages[1].Metrics, metric => metric.Key == "collectedMembers").Value);

        var followingOnly = await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryPage>(
            TASKS + "?kind=platformCollection&type=CollectFollowers&origin=User");
        Assert.Equal(follower.Id, Assert.Single(followingOnly!.Items).Id);
        using var preview = await fixture.Admin.SendAsync(HttpMethod.Post, TASKS + "/active", new TaskHistoryActiveRequest([WORKER]));
        preview.EnsureSuccessStatusCode();
        var byWorker = (await preview.Content.ReadFromJsonAsync<Dictionary<string, BackgroundTaskSummary[]>>())!;
        Assert.Equal(page.Items.Select(row => row.Id).Order(), byWorker[WORKER].Where(row => row.Kind == "platformCollection").Select(row => row.Id).Order());

        var own = (await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryPage>("/api/tasks?kind=platformCollection"))!;
        Assert.Empty(own.Items);
        using var ownDetail = await fixture.Admin.Client.GetAsync("/api/tasks/platformCollection/" + follower.Id);
        Assert.Equal(HttpStatusCode.NotFound, ownDetail.StatusCode);
    }

    [MongoHttpFact]
    public async Task VideoHistoryGroupsCurrentStatisticsUnderItsDirectoryAndLeavesLegacyTimesUnknown()
    {
        await using var fixture = await FixtureAsync();
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        const string DIRECTORY = "visible-directory";
        const string ACTIVE_BATCH = "visible-current";
        const string LIVE = "visible-current-child";
        PlatformCollectionJob Directory(string id, string? batch, int count) => new()
        {
            Id = id, StreamerId = "video-history-streamer", Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, State = "Completed",
            IsActive = false, DirectoryComplete = true, ItemCount = count, CreatedAtUtc = CREATED, FinishedAtUtc = CREATED.AddSeconds(12),
            LastStatisticsBatchId = batch, StatisticsScheduledAtUtc = batch is null ? null : CREATED.AddSeconds(13)
        };
        PlatformCollectionJob Statistics(string id, string? batch, string parent, string state, DateTime? start, DateTime? end) => new()
        {
            Id = id, Kind = PlatformCollectionAssignment.VIDEO_STATISTICS, StatisticsBatchId = batch, DirectoryJobId = parent,
            CreatedAtUtc = CREATED.AddSeconds(13), State = state, IsActive = state == "Running",
            CollectionStartedAtUtc = start, FinishedAtUtc = end,
            RequestStartedAtUtc = CREATED.AddSeconds(21), WorkerId = "video-history-node"
        };
        var current = Directory(DIRECTORY, ACTIVE_BATCH, 2);
        current.CollectionStartedAtUtc = CREATED.AddSeconds(1);
        current.PublishingStartedAtUtc = CREATED.AddSeconds(11);
        current.PublishedAtUtc = current.FinishedAtUtc;
        current.WorkerId = "video-directory-history-node";
        current.Attempts = 2;
        var old = Directory("visible-legacy-directory", null, 4);
        var done = Statistics(ACTIVE_BATCH + ":BV0000000001", ACTIVE_BATCH, current.Id, "Completed", CREATED.AddSeconds(20), CREATED.AddSeconds(22));
        var executing = Statistics(LIVE, ACTIVE_BATCH, current.Id, "Running", CREATED.AddSeconds(23), null);
        var inactiveOld = Statistics("previous-batch:BV0000000001", "previous-batch", current.Id, "Failed", null, CREATED.AddSeconds(30));
        var wrongParent = Statistics(ACTIVE_BATCH + ":BV0000000003", ACTIVE_BATCH, old.Id, "Completed", null, CREATED.AddSeconds(40));
        await jobs.InsertManyAsync([current, old, done, executing, inactiveOld, wrongParent]);

        const string query = TASKS + "?kind=platformCollection&type=CollectVideos";
        var list = (await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryPage>(query))!;
        Assert.Equal(2, list.Total);
        var active = Assert.Single(list.Items, row => row.Id == current.Id);
        var statistics = Assert.Single(active.Stages, stage => stage.Id == "CollectingVideoStatistics");
        Assert.Equal("Running", active.State);
        Assert.Equal(executing.WorkerId, active.WorkerId);
        Assert.Equal("Running", statistics.State);
        Assert.Equal(done.CollectionStartedAtUtc, statistics.StartedAtUtc);
        Assert.Null(statistics.FinishedAtUtc);
        Assert.Equal(2, Assert.Single(statistics.Metrics, metric => metric.Key == "totalVideos").Value);
        Assert.Equal(1, Assert.Single(statistics.Metrics, metric => metric.Key == "processedVideos").Value);
        Assert.Equal(active.Id, Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<TaskHistoryPage>(query + "&state=active"))!.Items).Id);
        var legacy = Assert.Single(list.Items, row => row.Id == old.Id);
        Assert.Null(legacy.Stages[1].StartedAtUtc);
        Assert.Null(legacy.Stages[2].StartedAtUtc);
        Assert.Null(legacy.Stages[3].StartedAtUtc);

        var logs = fixture.App.Services.GetRequiredService<TranscodeWorkerLogStore>();
        const string diagnostic = "Platform collection (VideoDirectory, data response): API code -400, ApiError.";
        await logs.AppendAsync(current.WorkerId, new()
        {
            StreamId = Guid.NewGuid().ToString("N"), BatchId = Guid.NewGuid().ToString("N"), Entries =
            [
                new() { Sequence = 1, TimestampUtc = DateTime.UtcNow, Level = "Warning", JobId = current.Id,
                    Stage = PlatformCollectionAssignment.VIDEO_DIRECTORY_STAGE, Message = diagnostic },
                new() { Sequence = 2, TimestampUtc = DateTime.UtcNow, Level = "Warning", JobId = old.Id,
                    Stage = PlatformCollectionAssignment.VIDEO_DIRECTORY_STAGE, Message = "Another directory." }
            ]
        });
        var directoryLogs = await fixture.Admin.Client.GetFromJsonAsync<TranscodeWorkerLogPage>(
            $"{TASKS}/platformCollection/{current.Id}/logs?stage={PlatformCollectionAssignment.VIDEO_DIRECTORY_STAGE}&attempt={active.Attempt}");
        Assert.Equal(diagnostic, Assert.Single(directoryLogs!.Entries).Message);

        var finalTime = CREATED.AddSeconds(25);
        await jobs.UpdateOneAsync(row => row.Id == executing.Id, Builders<PlatformCollectionJob>.Update
            .Set(row => row.State, "Unavailable").Set(row => row.IsActive, false).Set(row => row.FinishedAtUtc, finalTime)
            .Set(row => row.Error, "SourceUnavailable"));
        var detail = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(TASKS + "/platformCollection/" + current.Id))!;
        Assert.Equal("Partial", detail.State);
        Assert.Equal("Partial", detail.Stages[3].State);
        Assert.Equal(finalTime, detail.Stages[3].FinishedAtUtc);
        Assert.Equal("SourceUnavailable", detail.Stages[3].Error);
        Assert.Equal(1, Assert.Single(detail.Stages[3].Metrics, metric => metric.Key == "failedVideos").Value);
        using var childDetail = await fixture.Admin.Client.GetAsync(TASKS + "/platformCollection/" + executing.Id);
        Assert.Equal(HttpStatusCode.NotFound, childDetail.StatusCode);
    }

    private static async Task<HttpServerFixture> FixtureAsync()
    {
        var fixture = await HttpServerFixture.CreateAsync();
        try
        {
            await fixture.InstallAsync();
            await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
            await fixture.App.Services.GetServices<IHostedService>().OfType<PlatformCollector>().Single().StopAsync(default);
            await fixture.App.Services.GetServices<IHostedService>().OfType<AudienceGuardCollector>().Single().StopAsync(default);
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }
}
