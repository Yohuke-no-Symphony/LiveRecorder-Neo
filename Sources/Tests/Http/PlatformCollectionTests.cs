using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Xunit;
using Yohuke.DanmuCore.Models.Accounts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Bilibili;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证平台采集的资料发布、租约节流和各类型独立调度。</summary>
public sealed class PlatformCollectionTests
{
    [MongoHttpFact]
    public async Task FollowersPreserveRealZeroAndExpireAcrossGlobalCooldown()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, worker, target) = await PrepareAsync(fixture, false);
        await collection.TickAsync(default);
        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("Followers", first.Kind);
        Assert.Equal("9007199254740993", first.StreamerUid);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var claimed = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.NotNull(claimed.CollectionStartedAtUtc);
        Assert.Equal(claimed.RequestStartedAtUtc, claimed.CollectionStartedAtUtc);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken,
            new("RateLimited", first.Kind, time.GetUtcNow().UtcDateTime, RetryAfterSeconds: 120), default);
        var waiting = PlatformCollectionTaskStages.Summarize(await jobs.Find(row => row.Id == first.JobId).SingleAsync())[1];
        Assert.Equal("Waiting", waiting.State);
        Assert.Equal("RateLimited", waiting.Substate);
        Assert.Null(waiting.FinishedAtUtc);
        time.Advance(TimeSpan.FromSeconds(119));
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));

        time.Advance(TimeSpan.FromSeconds(1));
        var retry = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(first.JobId, retry.JobId);
        var result = new PlatformCollectionResult("Complete", retry.Kind, time.GetUtcNow().UtcDateTime, FollowerCount: 0);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, retry.JobId, retry.LeaseToken, result, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, retry.JobId, retry.LeaseToken, result, default);
        var snapshots = fixture.Context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION);
        var sample = Assert.Single(await snapshots.Find(row => row.StreamerId == target.Id).ToListAsync());
        Assert.Equal(0, sample.Followers);
        Assert.Equal("Complete", sample.Status);
        var completed = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.Equal(claimed.CollectionStartedAtUtc, completed.CollectionStartedAtUtc);
        Assert.True(completed.RequestStartedAtUtc > completed.CollectionStartedAtUtc);
        Assert.NotNull(completed.PublishingStartedAtUtc);
        Assert.Equal(completed.FinishedAtUtc, completed.PublishedAtUtc);
        Assert.All(PlatformCollectionTaskStages.Summarize(completed), stage => Assert.Equal("Completed", stage.State));
        var disabled = await collection.SetEnabledAsync(target.Id, false, default);
        Assert.False(disabled.Enabled);
        time.Advance(TimeSpan.FromDays(2));
        await collection.TickAsync(default);
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(1, await snapshots.CountDocumentsAsync(row => row.StreamerId == target.Id));
    }

    [MongoHttpFact]
    public async Task PublishesVideoDirectoryOnlyAfterItsLastInScopePageAndKeepsStatisticsSeparate()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, worker, target) = await PrepareAsync(fixture, true);
        Assert.Equal(new(1, 0), await collection.RefreshAllAsync(default));
        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(PlatformCollectionAssignment.VIDEO_DIRECTORY, first.Kind);
        var credentials = await collection.CredentialsAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, default);
        Assert.Equal("99", credentials.AccountUid);
        var now = time.GetUtcNow().UtcDateTime;
        PlatformVideoDirectoryItem Video(int number, DateTime publishedAt) =>
            new("BV" + number.ToString("D10"), number.ToString(), first.StreamerUid, "文章 " + number, publishedAt);
        var firstPage = new PlatformCollectionResult("Complete", first.Kind, now, Directory: new(1, 30, 31,
            Enumerable.Range(1, 30).Select(number => Video(number, now.AddMinutes(-number))).ToArray()));
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, firstPage, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, firstPage, default);
        Assert.Null(await collection.ReadPublishedDirectoryAsync(target.Id, default));
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var inProgress = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.Null(inProgress.PublishingStartedAtUtc);
        var directoryStage = PlatformCollectionTaskStages.Summarize(inProgress)[1];
        Assert.Equal("Waiting", directoryStage.State);
        Assert.Equal(1, Assert.Single(directoryStage.Metrics, metric => metric.Key == "completedPages").Value);

        time.Advance(TimeSpan.FromSeconds(11));
        var second = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(first.JobId, second.JobId);
        Assert.Equal(2, second.Page);
        await collection.CredentialsAsync(worker.Id, worker.SecretHash, second.JobId, second.LeaseToken, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, second.JobId, second.LeaseToken,
            new("Complete", second.Kind, time.GetUtcNow().UtcDateTime, Directory: new(2, 30, 31, [Video(31, now.AddDays(-91))])), default);
        var directory = Assert.IsType<PlatformCollectionJob>(await collection.ReadPublishedDirectoryAsync(target.Id, default));
        Assert.Equal(first.JobId, directory.Id);
        Assert.Equal(30, directory.ItemCount);
        Assert.Null(await collection.ReadPublishedDirectoryAsync(target.Id, default, asOfUtc: now));
        Assert.Equal(inProgress.CollectionStartedAtUtc, directory.CollectionStartedAtUtc);
        Assert.NotNull(directory.PublishingStartedAtUtc);
        Assert.Equal(directory.FinishedAtUtc, directory.PublishedAtUtc);
        Assert.Equal("Waiting", PlatformCollectionTaskStages.Summarize(directory)[3].State);

        await collection.TickAsync(default);
        time.Advance(TimeSpan.FromSeconds(11));
        var statistics = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(PlatformCollectionAssignment.VIDEO_STATISTICS, statistics.Kind);
        var parent = await jobs.Find(row => row.Id == directory.Id).SingleAsync();
        var child = await jobs.Find(row => row.Id == statistics.JobId).SingleAsync();
        Assert.NotNull(parent.LastStatisticsBatchId);
        Assert.Equal(parent.LastStatisticsBatchId, child.StatisticsBatchId);
        Assert.Equal(parent.Id, child.DirectoryJobId);
        var denied = await Assert.ThrowsAsync<InfrastructureException>(() =>
            collection.CredentialsAsync(worker.Id, worker.SecretHash, statistics.JobId, statistics.LeaseToken, default));
        Assert.Equal(409, denied.StatusCode);
        var videos = fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION);
        var item = await videos.Find(row => row.DirectoryJobId == directory.Id && row.Bvid == statistics.Bvid).SingleAsync();
        await collection.CompleteAsync(worker.Id, worker.SecretHash, statistics.JobId, statistics.LeaseToken,
            new("Complete", statistics.Kind, time.GetUtcNow().UtcDateTime, Video: new(item.Bvid, item.Aid, item.StreamerUid,
                0, 2, 3, null, 4)), default);
        var snapshots = fixture.Context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
        var observed = Assert.Single(await snapshots.Find(row => row.StreamerId == target.Id).ToListAsync());
        Assert.Equal(0, observed.Views);
        Assert.Equal(3, observed.Coins);
        Assert.Null(observed.Favorites);
    }

    [MongoHttpFact]
    public async Task ResumedAndNewestDirectoryBatchesExecuteTheirOwnSharedVideoWithoutDuplicates()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, worker, target) = await PrepareAsync(fixture, true);
        var now = time.GetUtcNow().UtcDateTime;
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var videos = fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION);
        const string SHARED = "BV0000000001";
        const string FINISHED = "BV0000000002";
        const string RESUMING = "persisted-video-dispatch";
        PlatformCollectionJob PublishedDirectory(DateTime publishedAt, int count) => new()
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, StreamerId = target.Id, StreamerUid = target.Uid.ToString(),
            CreatedAtUtc = publishedAt.AddMinutes(-1), ObservedAtUtc = publishedAt, PublishedAtUtc = publishedAt,
            FinishedAtUtc = publishedAt, State = "Completed", IsActive = false, DirectoryComplete = true, ItemCount = count
        };
        PlatformVideo Video(PlatformCollectionJob directory, string bvid, string aid) => new()
        {
            Id = directory.Id + ":" + bvid, DirectoryJobId = directory.Id, StreamerId = directory.StreamerId,
            StreamerUid = directory.StreamerUid, Bvid = bvid, Aid = aid
        };
        var previous = PublishedDirectory(now.AddHours(-3), 2);
        previous.StatisticsBatchId = RESUMING;
        previous.StatisticsBatchStartedAtUtc = now.AddHours(-2);
        var latest = PublishedDirectory(now.AddHours(-1), 1);
        var previouslyFinished = new PlatformCollectionJob
        {
            Id = RESUMING + ":" + FINISHED, Kind = PlatformCollectionAssignment.VIDEO_STATISTICS, DirectoryJobId = previous.Id,
            StreamerId = target.Id, StreamerUid = previous.StreamerUid, Bvid = FINISHED, State = "Completed", IsActive = false
        };
        await jobs.InsertManyAsync([previous, latest, previouslyFinished]);
        await videos.InsertManyAsync([Video(previous, SHARED, "1"), Video(previous, FINISHED, "2"), Video(latest, SHARED, "1")]);

        await Task.WhenAll(collection.TickAsync(default),
            collection.QueueAsync(target.Id, PlatformCollectionAssignment.VIDEO_STATISTICS, default),
            collection.QueueAsync(target.Id, PlatformCollectionAssignment.VIDEO_STATISTICS, default));
        await collection.TickAsync(default);
        var children = await jobs.Find(row => row.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS).ToListAsync();
        Assert.Equal(3, children.Count);
        Assert.Equal("Completed", Assert.Single(children, row => row.Id == previouslyFinished.Id).State);
        var newLatest = await jobs.Find(row => row.Id == latest.Id).SingleAsync();
        var newPrevious = await jobs.Find(row => row.Id == previous.Id).SingleAsync();
        Assert.NotNull(newLatest.LastStatisticsBatchId);
        Assert.NotEqual(RESUMING, newLatest.LastStatisticsBatchId);
        Assert.Equal(RESUMING, newPrevious.LastStatisticsBatchId);
        Assert.Null(newPrevious.StatisticsBatchId);
        var active = children.Where(row => row.IsActive).ToArray();
        Assert.Equal(2, active.Length);
        Assert.All(active, row => Assert.Equal(SHARED, row.Bvid));
        Assert.Equal(RESUMING, Assert.Single(active, row => row.DirectoryJobId == previous.Id).StatisticsBatchId);
        Assert.Equal(newLatest.LastStatisticsBatchId, Assert.Single(active, row => row.DirectoryJobId == latest.Id).StatisticsBatchId);

        for (var i = 0; i < active.Length; i++)
        {
            var assignment = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal(SHARED, assignment.Bvid);
            await collection.CompleteAsync(worker.Id, worker.SecretHash, assignment.JobId, assignment.LeaseToken,
                new("Complete", assignment.Kind, time.GetUtcNow().UtcDateTime, Video: new(SHARED, "1", latest.StreamerUid, i,
                    null, null, null, null)), default);
            time.Advance(TimeSpan.FromSeconds(11));
        }
        Assert.Equal(2, await fixture.Context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION)
            .CountDocumentsAsync(row => row.Bvid == SHARED && row.Status == "Complete"));
    }

    [MongoHttpFact]
    public async Task DisablingCollectionCancelsUnstartedVideoDispatchAndReenableCreatesFreshBatch()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, _, target) = await PrepareAsync(fixture, true);
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var publishedAt = new DateTime(2026, 12, 3, 9, 30, 0, DateTimeKind.Utc);
        time.Advance(publishedAt - time.GetUtcNow().UtcDateTime);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { VideoCron = "0 0 1 1 *" };
            return value;
        });
        var directory = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, StreamerId = target.Id, StreamerUid = target.Uid.ToString(),
            State = "Completed", IsActive = false, DirectoryComplete = true, ItemCount = 1,
            CreatedAtUtc = publishedAt.AddSeconds(-2), ObservedAtUtc = publishedAt, PublishedAtUtc = publishedAt, FinishedAtUtc = publishedAt
        };
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        await jobs.InsertOneAsync(directory);
        await fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION).InsertOneAsync(new()
        {
            DirectoryJobId = directory.Id, StreamerId = directory.StreamerId, StreamerUid = directory.StreamerUid, Bvid = "BV0000000001"
        });
        var detailPath = "/api/admin/worker-tasks/platformCollection/" + directory.Id;
        time.Advance(TimeSpan.FromSeconds(5));
        await collection.SetEnabledAsync(target.Id, false, default);

        var cancelled = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(detailPath))!;
        Assert.Equal("Cancelled", cancelled.State);
        Assert.Equal("Completed", cancelled.Stages[2].State);
        Assert.Equal("Cancelled", cancelled.Stages[3].State);
        Assert.Null(cancelled.Stages[3].StartedAtUtc);
        Assert.NotNull(cancelled.Stages[3].FinishedAtUtc);
        Assert.Equal(cancelled.FinishedAtUtc, cancelled.Stages[3].FinishedAtUtc);
        Assert.Equal(1, Assert.Single(cancelled.Stages[3].Metrics, metric => metric.Key == "cancelledVideos").Value);
        Assert.Equal(0, await jobs.CountDocumentsAsync(row => row.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS));

        await collection.SetEnabledAsync(target.Id, true, default);
        await collection.TickAsync(default);
        Assert.Equal(0, await jobs.CountDocumentsAsync(row => row.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS));
        Assert.Equal("Cancelled", (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(detailPath))!.State);
        await collection.QueueAsync(target.Id, PlatformCollectionAssignment.VIDEO_STATISTICS, default);
        var resumed = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(detailPath))!;
        Assert.Equal("Queued", resumed.State);
        Assert.Equal("Waiting", resumed.Stages[3].State);
        Assert.Null(resumed.Stages[3].FinishedAtUtc);
        Assert.Equal(1, await jobs.CountDocumentsAsync(row => row.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS && row.IsActive));
        Assert.Null((await jobs.Find(row => row.Id == directory.Id).SingleAsync()).StatisticsDispatchCancelledAtUtc);
    }

    [MongoHttpFact]
    public async Task CronQueuesOncePerMatchingLocalMinuteAndKeepsDirectoryStatisticsInItsBatch()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, _, target) = await PrepareAsync(fixture, false);
        var settings = fixture.App.Services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(value =>
        {
            value.TimeZone = "Asia/Shanghai";
            value.DataCollection = value.EffectiveDataCollection() with
            {
                VideosEnabled = true, FollowerCron = "*/15 18-20 * * 1-5", VideoCron = "30 18 * * 1-5"
            };
            return value;
        });
        var monday = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        time.Advance(monday.AddSeconds(-10) - time.GetUtcNow().UtcDateTime);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var directory = new PlatformCollectionJob
        {
            StreamerId = target.Id, StreamerUid = target.Uid.ToString(), Kind = "VideoDirectory",
            IsActive = false, DirectoryComplete = true, State = "Completed", CreatedAtUtc = monday.AddDays(-2),
            ObservedAtUtc = monday.AddDays(-2), FinishedAtUtc = monday.AddDays(-2), StatisticsScheduledAtUtc = monday.AddDays(-2)
        };
        await jobs.InsertOneAsync(directory);
        await fixture.Context.Collection<PlatformVideo>(PlatformVideo.COLLECTION).InsertOneAsync(new()
        {
            DirectoryJobId = directory.Id, StreamerId = target.Id, StreamerUid = directory.StreamerUid, Bvid = "BV0000000001"
        });
        var before = await collection.ReadStatusAsync(target.Id, default);
        Assert.Equal(monday, before.Kinds.Single(kind => kind.Kind == "Followers").DueAtUtc);
        Assert.Equal(monday.AddMinutes(30), before.Kinds.Single(kind => kind.Kind == "VideoDirectory").DueAtUtc);
        await collection.TickAsync(default);
        Assert.Equal(1, await jobs.CountDocumentsAsync(_ => true));

        time.Advance(TimeSpan.FromSeconds(25));
        await collection.TickAsync(default);
        var first = await jobs.Find(job => job.Kind == "Followers").SingleAsync();
        Assert.Equal("Automatic", first.Provenance?.Origin);
        await jobs.UpdateOneAsync(job => job.Id == first.Id, Builders<PlatformCollectionJob>.Update
            .Set(job => job.IsActive, false).Set(job => job.State, "Completed").Set(job => job.FinishedAtUtc, time.GetUtcNow().UtcDateTime));
        await collection.TickAsync(default);
        Assert.Equal(1, await jobs.CountDocumentsAsync(job => job.Kind == "Followers"));

        time.Advance(TimeSpan.FromMinutes(16));
        await collection.TickAsync(default);
        Assert.Equal(2, await jobs.CountDocumentsAsync(_ => true));
        time.Advance(TimeSpan.FromMinutes(14));
        await collection.TickAsync(default);
        Assert.Equal(2, await jobs.CountDocumentsAsync(job => job.Kind == "Followers"));
        Assert.Equal(2, await jobs.CountDocumentsAsync(job => job.Kind == "VideoDirectory"));
        Assert.Equal(0, await jobs.CountDocumentsAsync(job => job.Kind == "VideoStatistics"));
    }

    private static async Task<(PlatformCollectionService Service, BandwidthTestTimeProvider Time, TranscodeWorker Worker,
        Streamer Target)> PrepareAsync(HttpServerFixture fixture, bool videos)
    {
        await fixture.InstallAsync();
        var services = fixture.App.Services;
        await services.GetServices<IHostedService>().OfType<PlatformCollector>().Single().StopAsync(default);
        var time = new BandwidthTestTimeProvider();
        time.Advance(DateTime.UtcNow - DateTime.UnixEpoch);
        var target = new Streamer { RoomId = 100, Uid = 9007199254740993L, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        var worker = new TranscodeWorker
        {
            Kind = "Analytics", SecretHash = TranscodeWorkerService.SecretHash("platform-test"),
            Capabilities = new()
            {
                PlatformCollectionExecutionVersion = PlatformCollectionAssignment.EXECUTION_VERSION,
                PlatformFollowerExecutionVersion = videos ? 0 : PlatformCollectionAssignment.EXECUTION_VERSION,
                PlatformVideoExecutionVersion = videos ? PlatformCollectionAssignment.EXECUTION_VERSION : 0
            }
        };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(target);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        var account = new BilibiliAccount
        {
            Uid = 99,
            ProtectedCredentials = services.GetRequiredService<ISecretProtector>().Protect(JsonSerializer.Serialize(
                new BilibiliLoginCredentials { Cookie = "SESSDATA=test;bili_jct=test;DedeUserID=99" }))
        };
        await fixture.Context.Collection<BilibiliAccount>("bilibili_accounts").InsertOneAsync(account);
        var settings = services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with
            {
                AccountId = account.Id, MedalsEnabled = false, GuardsEnabled = false, FollowersEnabled = !videos, VideosEnabled = videos,
                FollowerCron = null, VideoCron = null
            };
            return value;
        });
        var collection = new PlatformCollectionService(fixture.Context, settings, services.GetRequiredService<IAppPaths>(), time,
            services.GetRequiredService<BilibiliService>(), services.GetRequiredService<AudienceGuardCollectionService>(),
            services.GetRequiredService<AudienceMedalCollectionService>(), services.GetRequiredService<ILogger<PlatformCollectionService>>());
        return (collection, time, worker, target);
    }
}
