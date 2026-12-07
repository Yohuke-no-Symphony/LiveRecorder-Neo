using System.Net;
using System.Net.Http.Headers;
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
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证平台采集的资料发布、租约节流和各类型独立调度。</summary>
public sealed class PlatformCollectionTests
{
    [MongoHttpFact]
    public async Task AutomaticPreferenceIsScopedToOneStreamerAndKeepsManualCollectionAvailable()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, _, _, target) = await PrepareAsync(fixture, false);
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        await streamers.UpdateOneAsync(row => row.Id == target.Id,
            Builders<Streamer>.Update.Unset(row => row.AutomaticCollection));
        var other = new Streamer { Uid = 88, RoomId = 123, DataCollectionEnabled = true };
        await streamers.InsertOneAsync(other);
        var path = $"/api/archives/streamers/{target.Id}/collection";
        var preferencePath = path + "/automatic/Followers";

        using var denied = await fixture.NewBrowser().SendAsync(HttpMethod.Put, preferencePath, new { enabled = false });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.All((await collection.ReadStatusAsync(target.Id, default)).Kinds, kind => Assert.True(kind.AutomaticEnabled));

        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var saved = await fixture.Admin.SendAsync(HttpMethod.Put, preferencePath, new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var response = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(response.GetProperty("enabled").GetBoolean());
        foreach (var job in response.GetProperty("jobs").EnumerateArray())
        {
            Assert.Equal(job.GetProperty("kind").GetString() != "Followers", job.GetProperty("automaticEnabled").GetBoolean());
        }

        await collection.TickAsync(default);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        Assert.Equal(other.Id, (await jobs.Find(row => row.Kind == "Followers").SingleAsync()).StreamerId);
        using var refreshed = await fixture.Admin.SendAsync(HttpMethod.Post, path + "/refresh", new { kind = "Followers" });
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var manual = await jobs.Find(row => row.StreamerId == target.Id && row.Kind == "Followers").SingleAsync();
        Assert.Equal("User", manual.Provenance?.Origin);
        var state = (await collection.ReadStatusAsync(target.Id, default)).Kinds.Single(kind => kind.Kind == "Followers");
        Assert.False(state.AutomaticEnabled);
        Assert.Equal("Queued", state.State);
        Assert.Null(state.DueAtUtc);
    }

    [MongoHttpFact]
    public async Task VideoAliasesShareOneAutomaticPreferenceAndDeduplicateTheEntireManualBatch()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, worker, target) = await PrepareAsync(fixture, true);
        var firstSlot = new DateTime(2026, 12, 3, 10, 0, 10, DateTimeKind.Utc);
        time.Advance(firstSlot - time.GetUtcNow().UtcDateTime);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.TimeZone = "UTC";
            value.DataCollection = value.EffectiveDataCollection() with { VideoCron = "*/10 * * * *" };
            return value;
        });
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        foreach (var directoryEnabled in new[] { false, true })
        {
            await streamers.UpdateOneAsync(row => row.Id == target.Id, Builders<Streamer>.Update
                .Set(row => row.AutomaticCollection.VideoDirectory, directoryEnabled)
                .Set(row => row.AutomaticCollection.VideoStatistics, !directoryEnabled));
            var legacy = await collection.ReadStatusAsync(target.Id, default);
            Assert.True(Assert.Single(legacy.Kinds, row => row.Kind == "VideoDirectory").AutomaticEnabled);
        }
        var disabled = await collection.SetAutomaticAsync(target.Id, "VideoStatistics", false, default);
        Assert.False(Assert.Single(disabled.Kinds, row => row.Kind == "VideoDirectory").AutomaticEnabled);
        Assert.DoesNotContain(disabled.Kinds, row => row.Kind == "VideoStatistics");
        await collection.TickAsync(default);
        Assert.Equal(0, await jobs.CountDocumentsAsync(row => row.StreamerId == target.Id));

        await Task.WhenAll(collection.QueueAsync(target.Id, "Videos", default),
            collection.QueueAsync(target.Id, "VideoDirectory", default), collection.QueueAsync(target.Id, "VideoStatistics", default));
        var directory = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("VideoDirectory", directory.Kind);
        const string BVID = "BV0000000001";
        await collection.CredentialsAsync(worker.Id, worker.SecretHash, directory.JobId, directory.LeaseToken, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, directory.JobId, directory.LeaseToken,
            new("Complete", directory.Kind, firstSlot, Directory: new(1, 30, 1,
                [new(BVID, "1", directory.StreamerUid, "测试投稿", firstSlot.AddHours(-1))])), default);
        await collection.QueueAsync(target.Id, "VideoDirectory", default);
        await collection.TickAsync(default);
        await collection.QueueAsync(target.Id, "VideoStatistics", default);
        await collection.TickAsync(default);
        Assert.Equal(1, await jobs.CountDocumentsAsync(row => row.Kind == "VideoDirectory"));
        var child = await jobs.Find(row => row.Kind == "VideoStatistics").SingleAsync();
        Assert.Equal(directory.JobId, child.DirectoryJobId);

        Assert.False(await jobs.Find(row => row.Kind == "VideoComments" || row.Kind == "VideoReplies").AnyAsync());

        time.Advance(TimeSpan.FromMinutes(1));
        var statistics = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(child.Id, statistics.JobId);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, statistics.JobId, statistics.LeaseToken,
            new("Complete", statistics.Kind, time.GetUtcNow().UtcDateTime, Video: new(BVID, "1", directory.StreamerUid,
                1, null, null, null, null)), default);
        var enabled = await collection.SetAutomaticAsync(target.Id, "Videos", true, default);
        Assert.True(Assert.Single(enabled.Kinds, row => row.Kind == "VideoDirectory").AutomaticEnabled);
        time.Advance(TimeSpan.FromMinutes(9));
        await collection.TickAsync(default);
        await collection.TickAsync(default);
        var next = await jobs.Find(row => row.Kind == "VideoDirectory" && row.IsActive).SingleAsync();
        Assert.NotEqual(directory.JobId, next.Id);
        Assert.Equal(1, await jobs.CountDocumentsAsync(row => row.Kind == "VideoStatistics"));
        var queued = await collection.ReadStatusAsync(target.Id, default);
        Assert.Equal(firstSlot.AddMinutes(1), Assert.Single(queued.Kinds, row => row.Kind == "VideoDirectory").ObservedAtUtc);
    }

    [MongoHttpFact]
    public async Task ClearingAPublishedDirectoryBeforeDispatchAllowsAnotherManualCollection()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, _, target) = await PrepareAsync(fixture, true);
        await collection.SetAutomaticAsync(target.Id, "videos", false, default);
        var now = time.GetUtcNow().UtcDateTime;
        var directory = new PlatformCollectionJob
        {
            StreamerId = target.Id, StreamerUid = target.Uid.ToString(), Kind = "VideoDirectory",
            State = "Completed", DirectoryComplete = true, IsActive = false, ItemCount = 1, CollectVideoComments = true,
            CreatedAtUtc = now, ObservedAtUtc = now, FinishedAtUtc = now, PublishedAtUtc = now
        };
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        await jobs.InsertOneAsync(directory);
        var cleanup = fixture.App.Services.GetRequiredService<PlatformArchiveCleanupService>();
        Assert.Equal(1, await cleanup.RunAsync(target.Id, "videos", true, null, false, default));
        var cleared = await jobs.Find(row => row.Id == directory.Id).SingleAsync();
        Assert.All(PlatformCollectionTaskStages.Summarize(cleared).Skip(3), stage => Assert.Equal("Skipped", stage.State));
        var status = await collection.ReadStatusAsync(target.Id, default);
        Assert.Equal("Completed", Assert.Single(status.Kinds, row => row.Kind == "VideoDirectory").State);
        Assert.Equal("Queued", (await collection.QueueAsync(target.Id, "videos", default)).State);
        Assert.NotEqual(cleared.Id, (await jobs.Find(row => row.IsActive).SingleAsync()).Id);
    }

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
        Assert.Equal("Running", waiting.State);
        Assert.Null(waiting.Substate);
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
    public async Task ConcurrentAutomaticClaimsAllowDifferentStreamersAndOneLeasePerWorkerAndUid()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, firstWorker, target) = await PrepareAsync(fixture, false);
        var services = fixture.App.Services;
        await services.GetServices<IHostedService>().OfType<AudienceGuardCollector>().Single().StopAsync(default);
        var guards = new AudienceGuardCollectionService(fixture.Context, services.GetRequiredService<ISettingsStore>(),
            services.GetRequiredService<IAppPaths>(), time);
        var secondWorker = CollectionWorker();
        var thirdWorker = CollectionWorker();
        var oldWorker = CollectionWorker(parallel: false);
        var other = new Streamer { Uid = 88, RoomId = 101, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        var sameUid = new Streamer { Uid = target.Uid, RoomId = 102, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        await fixture.Context.Collection<Streamer>("streamers").InsertManyAsync([other, sameUid]);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertManyAsync([secondWorker, thirdWorker, oldWorker]);
        await UpdatePolicyAsync(fixture, policy => policy with { ParallelCollectionEnabled = true, GuardsEnabled = true, GuardCron = null });
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(row => row.Id == firstWorker.Id,
            Builders<TranscodeWorker>.Update.Set(row => row.Capabilities.ParallelPlatformCollectionVersion,
                PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION));
        await collection.TickAsync(default);
        await guards.TickAsync(default);

        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(firstWorker.Id, firstWorker.SecretHash, default));
        Assert.Null(await collection.ClaimAsync(firstWorker.Id, firstWorker.SecretHash, default));
        var concurrent = await Task.WhenAll(collection.ClaimAsync(secondWorker.Id, secondWorker.SecretHash, default),
            collection.ClaimAsync(thirdWorker.Id, thirdWorker.SecretHash, default));
        var otherStreamer = Assert.Single(concurrent.OfType<PlatformCollectionAssignment>());
        Assert.Equal(new[] { "88", "9007199254740993" }, new[] { first.StreamerUid, otherStreamer.StreamerUid }.Order());
        var (activeWorker, idleWorker) = concurrent[0] is not null ? (secondWorker, thirdWorker) : (thirdWorker, secondWorker);
        Assert.Null(await guards.ClaimAsync(idleWorker.Id, idleWorker.SecretHash, default));
        await collection.CompleteAsync(activeWorker.Id, activeWorker.SecretHash, otherStreamer.JobId, otherStreamer.LeaseToken,
            new("Complete", otherStreamer.Kind, time.GetUtcNow().UtcDateTime, FollowerCount: 0), default);
        var guard = Assert.IsType<GuardRosterAssignment>(await guards.ClaimAsync(idleWorker.Id, idleWorker.SecretHash, default));
        Assert.Equal(otherStreamer.StreamerUid, guard.StreamerUid);
        var manual = new Streamer { Uid = 89, RoomId = 103, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(manual);
        await collection.QueueAsync(manual.Id, "Followers", default, TaskProvenance.User("operator", "Operator"));
        Assert.Null(await collection.ClaimAsync(oldWorker.Id, oldWorker.SecretHash, default));
        await UpdatePolicyAsync(fixture, policy => policy with { ParallelCollectionEnabled = false });
        Assert.Null(await collection.ClaimAsync(oldWorker.Id, oldWorker.SecretHash, default));
    }

    [MongoHttpFact]
    public async Task ManualRefreshAndLegacyWorkerUseAnExclusiveLeaseWhenParallelCollectionIsEnabled()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, oldWorker, target) = await PrepareAsync(fixture, false);
        var worker = CollectionWorker();
        var other = new Streamer { Uid = 88, RoomId = 101, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(other);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        await UpdatePolicyAsync(fixture, policy => policy with { ParallelCollectionEnabled = true });
        await collection.QueueAsync(target.Id, "Followers", default, TaskProvenance.User("operator", "Operator"));
        time.Advance(TimeSpan.FromSeconds(1));
        await collection.TickAsync(default);

        var manual = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(oldWorker.Id, oldWorker.SecretHash, default));
        Assert.Equal("9007199254740993", manual.StreamerUid);
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        await collection.CompleteAsync(oldWorker.Id, oldWorker.SecretHash, manual.JobId, manual.LeaseToken,
            new("Complete", manual.Kind, time.GetUtcNow().UtcDateTime, FollowerCount: 0), default);
        time.Advance(TimeSpan.FromSeconds(11));
        var automatic = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("88", automatic.StreamerUid);
    }

    [MongoHttpFact]
    public async Task ParallelRateLimitWaitsForManualFloorAndRetryAfterWithoutConsumingFailureAttempts()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, _, _) = await PrepareAsync(fixture, false);
        var worker = CollectionWorker();
        var parallel = CollectionWorker();
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertManyAsync([worker, parallel]);
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(
            new() { Uid = 88, RoomId = 101, Enabled = false, IsMonitored = false, DataCollectionEnabled = true });
        await UpdatePolicyAsync(fixture, policy => policy with { ParallelCollectionEnabled = true, RateLimitRetryMinutes = 3 });
        await collection.TickAsync(default);
        var claim = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var inFlight = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(parallel.Id, parallel.SecretHash, default));
        var initial = claim;
        var additional = new Streamer { Uid = 89, RoomId = 102, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        var limitCount = 0;

        foreach (var (retryAfter, expectedSeconds) in new (int? RetryAfter, int WaitSeconds)[] { (30, 180), (240, 240), (null, 180), (null, 180) })
        {
            limitCount++;
            var limited = new PlatformCollectionResult("RateLimited", claim.Kind, time.GetUtcNow().UtcDateTime,
                Error: "PlatformCooldown", RetryAfterSeconds: retryAfter);
            var due = time.GetUtcNow().AddSeconds(expectedSeconds);
            await collection.CompleteAsync(worker.Id, worker.SecretHash, claim.JobId, claim.LeaseToken, limited, default);
            if (claim == initial)
            {
                await collection.CompleteAsync(parallel.Id, parallel.SecretHash, inFlight.JobId, inFlight.LeaseToken,
                    new("Complete", inFlight.Kind, time.GetUtcNow().UtcDateTime, FollowerCount: 0), default);
                await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(additional);
                await collection.TickAsync(default);
                Assert.True(await jobs.Find(row => row.StreamerId == additional.Id && row.IsActive).AnyAsync());
                Assert.Null(await collection.ClaimAsync(parallel.Id, parallel.SecretHash, default));
                await collection.SetEnabledAsync(additional.Id, false, default);
            }
            time.Advance(TimeSpan.FromSeconds(1));
            await collection.CompleteAsync(worker.Id, worker.SecretHash, claim.JobId, claim.LeaseToken, limited, default);
            var waiting = await jobs.Find(row => row.Id == initial.JobId).SingleAsync();
            Assert.True(waiting.IsActive);
            Assert.Equal(0, waiting.Attempts);
            Assert.Equal(due.ToUnixTimeMilliseconds(), new DateTimeOffset(waiting.DueAtUtc).ToUnixTimeMilliseconds());
            Assert.Equal(limitCount, (await clock.Find(row => row.Id == "global").SingleAsync()).RateLimitedAttempts);
            time.Advance(TimeSpan.FromSeconds(expectedSeconds - 2));
            Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            time.Advance(TimeSpan.FromSeconds(1));
            claim = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal(initial.JobId, claim.JobId);
            Assert.Equal(initial.Page, claim.Page);
        }

        await collection.CompleteAsync(worker.Id, worker.SecretHash, claim.JobId, claim.LeaseToken,
            new("Complete", claim.Kind, time.GetUtcNow().UtcDateTime, FollowerCount: 0), default);
        Assert.Equal("Completed", (await jobs.Find(row => row.Id == initial.JobId).SingleAsync()).State);
        Assert.Equal(0, (await clock.Find(row => row.Id == "global").SingleAsync()).RateLimitedAttempts);
    }

    [MongoHttpFact]
    public async Task AutomaticRateLimitBacksOffToSixtyFourMinutesAndResetsAfterSuccess()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, worker, target) = await PrepareAsync(fixture, false);
        await collection.TickAsync(default);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var assignment = first;
        foreach (var minutes in new[] { 1, 2, 4, 8, 16, 32, 64, 64 })
        {
            var due = time.GetUtcNow().AddMinutes(minutes).ToUnixTimeMilliseconds();
            await collection.CompleteAsync(worker.Id, worker.SecretHash, assignment.JobId, assignment.LeaseToken,
                new("RateLimited", assignment.Kind, time.GetUtcNow().UtcDateTime), default);
            var pending = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
            Assert.Equal(due, new DateTimeOffset(pending.DueAtUtc).ToUnixTimeMilliseconds());
            time.Advance(TimeSpan.FromMinutes(minutes));
            assignment = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal(first.JobId, assignment.JobId);
        }
        await collection.CompleteAsync(worker.Id, worker.SecretHash, assignment.JobId, assignment.LeaseToken,
            new("Complete", assignment.Kind, time.GetUtcNow().UtcDateTime, FollowerCount: 1), default);
        time.Advance(TimeSpan.FromMinutes(1));
        await collection.QueueAsync(target.Id, "Followers", default);
        var next = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.NotEqual(first.JobId, next.JobId);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, next.JobId, next.LeaseToken,
            new("RateLimited", next.Kind, time.GetUtcNow().UtcDateTime), default);
        var retried = await jobs.Find(row => row.Id == next.JobId).SingleAsync();
        Assert.Equal(time.GetUtcNow().AddMinutes(1).ToUnixTimeMilliseconds(), new DateTimeOffset(retried.DueAtUtc).ToUnixTimeMilliseconds());
    }

    [MongoHttpFact]
    public async Task RecoversAPersistedCooldownWhenTheProcessStopsBeforeUpdatingTheLeasedPage()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, _, _) = await PrepareAsync(fixture, false);
        var worker = CollectionWorker();
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        await UpdatePolicyAsync(fixture, policy => policy with { ParallelCollectionEnabled = true });
        await collection.TickAsync(default);
        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var pending = new PlatformRequestDeferral(PlatformCollectionCoordinator.PLATFORM, first.JobId, worker.Id,
            worker.SecretHash, TranscodeWorkerService.SecretHash(first.LeaseToken), time.GetUtcNow().UtcDateTime.AddMinutes(3), true);
        await clock.UpdateOneAsync(row => row.Id == "global", Builders<AudienceMedalClock>.Update
            .Set(row => row.CooldownUntilUtc, pending.UntilUtc).Set(row => row.RateLimitedUntilUtc, pending.UntilUtc)
            .Set(row => row.RateLimitedAttempts, 1).Set(row => row.PendingDeferral, pending));
        Assert.Equal(1, (await jobs.Find(row => row.Id == first.JobId).SingleAsync()).Attempts);

        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var waiting = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.True(waiting.IsActive);
        Assert.Null(waiting.LeaseTokenHash);
        Assert.Equal(0, waiting.Attempts);
        Assert.Equal(new DateTimeOffset(pending.UntilUtc).ToUnixTimeMilliseconds(), new DateTimeOffset(waiting.DueAtUtc).ToUnixTimeMilliseconds());
        var recovered = await clock.Find(row => row.Id == "global").SingleAsync();
        Assert.Null(recovered.PendingDeferral);
        Assert.Empty(recovered.ParallelLeases);

        await clock.UpdateOneAsync(row => row.Id == "global", Builders<AudienceMedalClock>.Update.Set(row => row.PendingDeferral, pending));
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(0, (await jobs.Find(row => row.Id == first.JobId).SingleAsync()).Attempts);
        Assert.Equal(1, (await clock.Find(row => row.Id == "global").SingleAsync()).RateLimitedAttempts);

        time.Advance(TimeSpan.FromMinutes(3));
        var resumed = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(first.JobId, resumed.JobId);
        Assert.Equal(first.Page, resumed.Page);
        Assert.NotEqual(first.LeaseToken, resumed.LeaseToken);
    }

    [MongoHttpFact]
    public async Task CollectionPermitRejectsForeignLeaseAndDefersAnExistingLeaseDuringGlobalCooldown()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await PrepareAsync(fixture, false);
        var collection = fixture.App.Services.GetRequiredService<PlatformCollectionService>();
        var firstSecret = TranscodeWorkerService.NewSecret();
        var secondSecret = TranscodeWorkerService.NewSecret();
        var firstWorker = CollectionWorker(secret: firstSecret);
        var secondWorker = CollectionWorker(secret: secondSecret);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertManyAsync([firstWorker, secondWorker]);
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(
            new() { Uid = 88, RoomId = 101, Enabled = false, IsMonitored = false, DataCollectionEnabled = true });
        await UpdatePolicyAsync(fixture, policy => policy with { ParallelCollectionEnabled = true, RateLimitRetryMinutes = 3 });
        await collection.TickAsync(default);
        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(firstWorker.Id, firstWorker.SecretHash, default));
        var second = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(secondWorker.Id, secondWorker.SecretHash, default));
        var browser = fixture.NewBrowser();
        async Task<HttpResponseMessage> RequestPermitAsync(TranscodeWorker worker, string secret, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/worker/analytics/collection/request-permit");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            request.Headers.Add("X-Worker-Id", worker.Id);
            request.Headers.Add("X-Collection-Lease-Token", token);
            return await browser.Client.SendAsync(request);
        }

        using var foreign = await RequestPermitAsync(firstWorker, firstSecret, second.LeaseToken);
        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);
        using var valid = await RequestPermitAsync(firstWorker, firstSecret, first.LeaseToken);
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);
        await collection.CompleteAsync(firstWorker.Id, firstWorker.SecretHash, first.JobId, first.LeaseToken,
            new("RateLimited", first.Kind, DateTime.UtcNow, Error: "PlatformCooldown"), default);
        using var delayed = await RequestPermitAsync(secondWorker, secondSecret, second.LeaseToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, delayed.StatusCode);
        var delay = Assert.IsType<TimeSpan>(delayed.Headers.RetryAfter?.Delta);
        Assert.InRange(delay.TotalSeconds, 150, 180);

        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var source = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        var deferred = await jobs.Find(row => row.Id == second.JobId).SingleAsync();
        Assert.Equal(source.DueAtUtc, deferred.DueAtUtc);
        Assert.True(deferred.IsActive);
        Assert.Null(deferred.LeaseTokenHash);
        Assert.Equal(0, deferred.Attempts);
    }

    [MongoHttpFact]
    public async Task ParallelAuthenticatedClaimsReserveDifferentPoolAccountsAndHonorAnExplicitAccount()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, _, _) = await PrepareAsync(fixture, true);
        var worker = CollectionWorker(videos: true);
        var secondWorker = CollectionWorker(videos: true);
        var thirdWorker = CollectionWorker(videos: true);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertManyAsync([worker, secondWorker, thirdWorker]);
        await fixture.Context.Collection<Streamer>("streamers").InsertManyAsync([
            new() { Uid = 88, RoomId = 101, Enabled = false, IsMonitored = false, DataCollectionEnabled = true },
            new() { Uid = 89, RoomId = 102, Enabled = false, IsMonitored = false, DataCollectionEnabled = true }
        ]);
        var accounts = fixture.Context.Collection<BilibiliAccount>("bilibili_accounts");
        var existing = await accounts.Find(_ => true).SingleAsync();
        var additional = new BilibiliAccount
        {
            Uid = 105,
            ProtectedCredentials = fixture.App.Services.GetRequiredService<ISecretProtector>().Protect(JsonSerializer.Serialize(
                new BilibiliLoginCredentials { Cookie = "SESSDATA=other;bili_jct=other;DedeUserID=105" }))
        };
        await accounts.InsertOneAsync(additional);
        await UpdatePolicyAsync(fixture, policy => policy with
        {
            ParallelCollectionEnabled = true, AccountId = null, CollectionAccountIds = [existing.Id, additional.Id]
        });
        await collection.TickAsync(default);

        var first = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var second = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(secondWorker.Id, secondWorker.SecretHash, default));
        var firstCredentials = await collection.CredentialsAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, default);
        var secondCredentials = await collection.CredentialsAsync(secondWorker.Id, secondWorker.SecretHash, second.JobId, second.LeaseToken, default);
        Assert.Equal(new[] { "105", "99" }, new[] { firstCredentials.AccountUid, secondCredentials.AccountUid }.Order());
        Assert.Null(await collection.ClaimAsync(thirdWorker.Id, thirdWorker.SecretHash, default));
        await UpdatePolicyAsync(fixture, policy => policy with { AccountId = firstCredentials.AccountUid == "99" ? existing.Id : additional.Id });

        var result = new PlatformCollectionResult("Complete", PlatformCollectionAssignment.VIDEO_DIRECTORY, time.GetUtcNow().UtcDateTime,
            Directory: new(1, second.PageSize, 0, []));
        await collection.CompleteAsync(secondWorker.Id, secondWorker.SecretHash, second.JobId, second.LeaseToken, result, default);
        Assert.Null(await collection.ClaimAsync(thirdWorker.Id, thirdWorker.SecretHash, default));
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, result, default);
        var third = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(thirdWorker.Id, thirdWorker.SecretHash, default));
        var thirdCredentials = await collection.CredentialsAsync(thirdWorker.Id, thirdWorker.SecretHash, third.JobId, third.LeaseToken, default);
        Assert.Equal(firstCredentials.AccountUid, thirdCredentials.AccountUid);
    }

    [MongoHttpFact]
    public Task RotatesAutomaticVideoBackfillByStreamerInSerialMode() => AssertAutomaticVideoRotationAsync(false);

    [MongoHttpFact]
    public Task RotatesAutomaticVideoBackfillByStreamerInParallelMode() => AssertAutomaticVideoRotationAsync(true);

    [MongoHttpFact]
    public async Task PublishesVideoDirectoryOnlyAfterItsLastInScopePageAndDispatchesStatisticsOnce()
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
        Assert.True(first.AcceptsPageProgress);
        var firstPage = new PlatformCollectionResult("Running", first.Kind, now, Directory: new(1, 30, 31,
            Enumerable.Range(1, 30).Select(number => Video(number, now.AddMinutes(-number))).ToArray()));
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, firstPage, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, firstPage, default);
        Assert.Null(await collection.ReadPublishedDirectoryAsync(target.Id, default));
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var inProgress = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.Null(inProgress.PublishingStartedAtUtc);
        var directoryStage = PlatformCollectionTaskStages.Summarize(inProgress)[1];
        Assert.Equal("Running", inProgress.State);
        Assert.Equal("Running", directoryStage.State);
        Assert.Null(directoryStage.Substate);
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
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
        Assert.Equal(2, observed.Likes);
        Assert.Equal(3, observed.Coins);
        Assert.Equal(4, observed.Replies);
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
        var (collection, time, worker, target) = await PrepareAsync(fixture, true);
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
        var fresh = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("VideoDirectory", fresh.Kind);
        Assert.NotEqual(directory.Id, fresh.JobId);
        await collection.CredentialsAsync(worker.Id, worker.SecretHash, fresh.JobId, fresh.LeaseToken, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, fresh.JobId, fresh.LeaseToken,
            new("Complete", fresh.Kind, time.GetUtcNow().UtcDateTime, Directory: new(1, 30, 1,
                [new("BV0000000001", "1", fresh.StreamerUid, "新批次投稿", publishedAt)])), default);
        await collection.TickAsync(default);
        var child = await jobs.Find(row => row.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS && row.IsActive).SingleAsync();
        Assert.Equal(fresh.JobId, child.DirectoryJobId);
        Assert.Equal("Cancelled", (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(detailPath))!.State);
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

    [MongoHttpFact]
    public async Task VideoCommentsResumeCursorRejectForeignRepliesAndStayUnderTheirDirectoryTask()
    {
        const string BVID = "BV0000000001";
        const string AID = "51";
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, legacy, target) = await PrepareAsync(fixture, true);
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var settings = fixture.App.Services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { VideoCommentsEnabled = true, VideoCron = "0 0 1 1 *" };
            return value;
        });
        var now = time.GetUtcNow().UtcDateTime;
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var uid = target.Uid.ToString();
        var video = new PlatformVideoDirectoryItem(BVID, AID, uid, "归档视频", now.AddDays(-1));
        var directoryId = await CollectVideoDirectoryAsync(service, legacy, target.Id, now, video);
        time.Advance(TimeSpan.FromSeconds(11));
        var stat = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(legacy.Id, legacy.SecretHash, default));
        Assert.Equal("VideoStatistics", stat.Kind);
        Assert.Equal(directoryId, stat.DirectoryJobId);
        await service.CompleteAsync(legacy.Id, legacy.SecretHash, stat.JobId, stat.LeaseToken,
            new("Complete", stat.Kind, time.GetUtcNow().UtcDateTime, Video: new(BVID, AID, uid, 101, 23, 5, 7, 19)), default);
        var snapshots = fixture.Context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
        var metrics = await snapshots.Find(row => row.StreamerId == target.Id && row.Bvid == BVID).SingleAsync();
        Assert.Equal(101, metrics.Views);
        Assert.Equal(23, metrics.Likes);
        Assert.Equal(5, metrics.Coins);
        Assert.Equal(7, metrics.Favorites);
        Assert.Equal(19, metrics.Replies);

        await service.QueueAsync(target.Id, "VideoStatistics", default);
        Assert.Equal(1, await jobs.CountDocumentsAsync(row => row.Kind == "VideoDirectory"));
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.Null(await service.ClaimAsync(legacy.Id, legacy.SecretHash, default));
        var workers = fixture.Context.Collection<TranscodeWorker>("transcodeWorkers");
        await workers.UpdateOneAsync(row => row.Id == legacy.Id, Builders<TranscodeWorker>.Update
            .Set(row => row.Capabilities.PlatformCommentExecutionVersion, PlatformCollectionAssignment.COMMENT_EXECUTION_VERSION));

        async Task<PlatformCollectionAssignment> Claim()
        {
            var lease = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(legacy.Id, legacy.SecretHash, default));
            Assert.Equal(BVID, lease.Bvid);
            Assert.Equal(AID, lease.Aid);
            Assert.Equal(directoryId, lease.DirectoryJobId);
            await service.CredentialsAsync(legacy.Id, legacy.SecretHash, lease.JobId, lease.LeaseToken, default);
            return lease;
        }
        Task Report(PlatformCollectionAssignment lease, PlatformCommentPage page, string status = "Complete") =>
            service.CompleteAsync(legacy.Id, legacy.SecretHash, lease.JobId, lease.LeaseToken,
                new(status, lease.Kind, time.GetUtcNow().UtcDateTime, Comments: page), default);

        var first = await Claim();
        Assert.Equal("VideoComments", first.Kind);
        Assert.Null(first.CommentCursor);
        PlatformCommentItem Item(string id, string? root, long count) => new(id, "9007199254740993", "观众", "原文",
            now.AddMinutes(-1), root, root, 0, count);
        var firstPage = new PlatformCommentPage(AID, null, 1, first.PageSize, true, [Item("111", null, 1)], "next:2");
        await Report(first, firstPage, "Running");
        await Report(first, firstPage);
        var stored = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.Equal(1, stored.ItemCount);
        Assert.Equal(1, stored.CompletedPages);
        Assert.Equal(2, stored.Page);
        Assert.Equal("Running", stored.State);
        var streamerStatus = await service.ReadStatusAsync(target.Id, default);
        Assert.Equal("Running", Assert.Single(streamerStatus.Kinds, row => row.Kind == "VideoDirectory").State);
        var activeTask = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(
            "/api/admin/worker-tasks/platformCollection/" + directoryId))!;
        var activeStage = Assert.Single(activeTask.Stages, stage => stage.Id == "CollectingVideoComments");
        Assert.Equal("Running", activeTask.State);
        Assert.Equal("Running", activeStage.State);
        Assert.Null(activeStage.Substate);
        Assert.Equal("next:2", stored.CommentCursor);
        Assert.Equal("归档视频", stored.VideoTitle);
        Assert.Equal(1, await jobs.CountDocumentsAsync(row => row.Kind == "VideoReplies"));
        Assert.Null(await service.ClaimAsync(legacy.Id, legacy.SecretHash, default));
        for (var i = 0; i < 2; i++)
        {
            time.Advance(TimeSpan.FromSeconds(11));
            var lease = await Claim();
            if (lease.Kind == "VideoReplies")
            {
                Assert.Equal("111", lease.RootRpid);
                var reply = Item("222", "111", 0) with { Uid = "67", Name = "回复作者", Text = "楼内回复" };
                var page = new PlatformCommentPage(AID, lease.RootRpid, 1, lease.PageSize, false, [reply]);
                var mismatch = await Assert.ThrowsAsync<InfrastructureException>(() => Report(lease, page with { Aid = "52" }));
                Assert.Equal(409, mismatch.StatusCode);
                var invalidProgress = await Assert.ThrowsAsync<InfrastructureException>(() => Report(lease, page, "Running"));
                Assert.Equal(400, invalidProgress.StatusCode);
                await Report(lease, page);
            }
            else
            {
                Assert.Equal(2, lease.Page);
                Assert.Equal("next:2", lease.CommentCursor);
                await Report(lease, new(AID, null, lease.Page, lease.PageSize, false, []));
            }
        }
        var detail = (await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(
            "/api/admin/worker-tasks/platformCollection/" + directoryId))!;
        Assert.Equal("Completed", detail.State);
        var roots = Assert.Single(detail.Stages, stage => stage.Id == "CollectingVideoComments");
        var replies = Assert.Single(detail.Stages, stage => stage.Id == "CollectingVideoReplies");
        Assert.Equal("Completed", roots.State);
        Assert.Equal(2, Assert.Single(roots.Metrics, metric => metric.Key == "completedPages").Value);
        Assert.Equal(1, Assert.Single(replies.Metrics, metric => metric.Key == "completedThreads").Value);

        var archive = fixture.App.Services.GetRequiredService<VideoCommentArchive>();
        var asOf = time.GetUtcNow().UtcDateTime.AddMinutes(1);
        var byAuthor = await archive.ReadAsync(null, null, "67", null, asOf, 1, default);
        var authored = Assert.Single(byAuthor.Items);
        Assert.Equal("楼内回复", authored.Text);
        Assert.Equal("111", authored.RootRpid);
        var thread = await archive.ThreadAsync(target.Id, BVID, "111", 1, asOf, default);
        Assert.Equal(authored, Assert.Single(thread.Items));
        Assert.Equal("111", authored.ParentRpid);
        var rootThread = await archive.ThreadAsync(target.Id, BVID, null, 1, asOf, default);
        Assert.Equal("原文", Assert.Single(rootThread.Items).Text);
        Assert.Equal(2, rootThread.ArchivedCount);

        time.Advance(TimeSpan.FromDays(8));
        var nextDirectoryId = await CollectVideoDirectoryAsync(service, legacy, target.Id, time.GetUtcNow().UtcDateTime, video);
        var next = await jobs.Find(row => row.Kind == "VideoComments" && row.IsActive).SingleAsync();
        Assert.NotNull(next.CommentCutoffUtc);
        await settings.UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { VideoCommentsEnabled = false };
            return value;
        });
        await jobs.UpdateOneAsync(row => row.Id == nextDirectoryId,
            Builders<PlatformCollectionJob>.Update.Set(row => row.StatisticsBatchId, "interrupted-dispatch"));
        await service.TickAsync(default);
        Assert.Equal("Cancelled", (await jobs.Find(row => row.Id == next.Id).SingleAsync()).State);
        Assert.False(await jobs.Find(row => row.StatisticsBatchId == "interrupted-dispatch" && row.Kind == "VideoComments").AnyAsync());
    }

    [MongoHttpFact]
    public async Task SkipsAnEmptyReplyPageAndArchivesLaterRepliesWithoutMarkingTheThreadFullyScanned()
    {
        const string BVID = "BV0000000001";
        const string AID = "51";
        const string ROOT = "111";
        const string OTHER_ROOT = "222";
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, target) = await PrepareAsync(fixture, true);
        await UpdatePolicyAsync(fixture, policy => policy with { VideoCommentsEnabled = true });
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(row => row.Id == worker.Id,
            Builders<TranscodeWorker>.Update.Set(row => row.Capabilities.PlatformCommentExecutionVersion,
                PlatformCollectionAssignment.COMMENT_EXECUTION_VERSION));
        var now = time.GetUtcNow().UtcDateTime;
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        await jobs.InsertOneAsync(new()
        {
            Kind = PlatformCollectionAssignment.VIDEO_COMMENTS, StreamerId = target.Id, StreamerUid = target.Uid.ToString(),
            DirectoryJobId = "directory", StatisticsBatchId = "batch", Bvid = BVID, Aid = AID, CreatedAtUtc = now, DueAtUtc = now
        });

        async Task<PlatformCollectionAssignment> Claim(string? root, int page)
        {
            time.Advance(TimeSpan.FromSeconds(11));
            var lease = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal(root, lease.RootRpid);
            Assert.Equal(page, lease.Page);
            await service.CredentialsAsync(worker.Id, worker.SecretHash, lease.JobId, lease.LeaseToken, default);
            return lease;
        }
        Task Report(PlatformCollectionAssignment lease, PlatformCommentPage page) =>
            service.CompleteAsync(worker.Id, worker.SecretHash, lease.JobId, lease.LeaseToken,
                new(page.HasMore ? "Running" : "Complete", lease.Kind, time.GetUtcNow().UtcDateTime, Comments: page), default);
        PlatformCommentItem Item(string rpid, string? root, long count = 0) =>
            new(rpid, "60", "观众", rpid, now, root, root, 0, count);

        var roots = await Claim(null, 1);
        await Report(roots, new(AID, null, 1, roots.PageSize, false, [Item(ROOT, null, 21), Item(OTHER_ROOT, null, 1)]));
        await jobs.UpdateOneAsync(row => row.RootRpid == OTHER_ROOT,
            Builders<PlatformCollectionJob>.Update.Set(row => row.DueAtUtc, now.AddMinutes(1)));
        var first = await Claim(ROOT, 1);
        Assert.True(first.AcceptsPartialReplyPages);
        var firstPage = Enumerable.Range(301, first.PageSize).Select(id => Item(id.ToString(), ROOT)).ToArray();
        await Report(first, new(AID, ROOT, 1, first.PageSize, true, firstPage));
        var second = await Claim(ROOT, 2);
        var gap = new PlatformCommentPage(AID, ROOT, 2, second.PageSize, true, []) { HasSkippedReplies = true };
        await Report(second, gap);
        await Report(second, gap);
        var inProgress = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.Equal("Running", inProgress.State);
        Assert.Equal(3, inProgress.Page);
        Assert.Equal(1, inProgress.CompletedPages);
        Assert.Equal(firstPage.Length, inProgress.ItemCount);

        var last = await Claim(ROOT, 3);
        var lastPage = new PlatformCommentPage(AID, ROOT, 3, last.PageSize, false, [Item("321", ROOT)]);
        await Report(last, lastPage);
        await Report(last, lastPage);
        var finished = await jobs.Find(row => row.Id == first.JobId).SingleAsync();
        Assert.Equal("Skipped", finished.State);
        Assert.False(finished.IsActive);
        Assert.Equal(2, finished.CompletedPages);
        Assert.Equal(firstPage.Length + 1, finished.ItemCount);
        time.Advance(TimeSpan.FromMinutes(1));
        var other = await Claim(OTHER_ROOT, 1);
        await Report(other, new(AID, OTHER_ROOT, 1, other.PageSize, false, [Item("401", OTHER_ROOT)]));
        Assert.Equal("Completed", (await jobs.Find(row => row.Id == other.JobId).SingleAsync()).State);
        var threads = fixture.Context.Collection<PlatformCommentThread>(PlatformCommentThread.COLLECTION);
        Assert.Null((await threads.Find(row => row.Rpid == ROOT).SingleAsync()).ScannedReplyCount);
        Assert.Equal(1, (await threads.Find(row => row.Rpid == OTHER_ROOT).SingleAsync()).ScannedReplyCount);
        var archive = fixture.App.Services.GetRequiredService<VideoCommentArchive>();
        var archived = await archive.ThreadAsync(target.Id, BVID, ROOT, 1, time.GetUtcNow().UtcDateTime, default);
        Assert.Equal(firstPage.Select(item => item.Rpid).Append("321"), archived.Items.Select(item => item.Rpid));
        Assert.Equal("Partial", archived.Coverage);
    }

    [MongoHttpFact]
    public async Task ClearedCommentArchiveRequiresASuccessfulFullScanBeforeIncrementalCollection()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, target) = await PrepareAsync(fixture, true);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { VideoCommentsEnabled = true };
            return value;
        });
        const string BVID = "BV0000000001";
        const string AID = "1";
        var now = DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds()).UtcDateTime;
        var oldObservation = now.AddHours(-2);
        var published = oldObservation.AddDays(-1);
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var oldScan = new PlatformCollectionJob
        {
            Kind = "VideoComments", StreamerId = target.Id, Bvid = BVID, Aid = AID, State = "Completed",
            IsActive = false, FinishedAtUtc = oldObservation, NewestCommentUtc = published
        };
        await jobs.InsertOneAsync(oldScan);
        var video = new PlatformVideoDirectoryItem(BVID, AID, target.Uid.ToString(), "归档投稿", published);
        var archive = fixture.App.Services.GetRequiredService<VideoCommentArchive>();
        var page = new PlatformCommentPage(AID, null, 1, 20, false,
            [new("100", "200", "观众", "历史评论", published, null, null, 0, 0)]);
        await archive.WritePageAsync(oldScan, page, oldObservation, default, oldObservation);

        var versions = fixture.Context.Collection<VideoCommentVersion>(VideoCommentVersion.COLLECTION);
        await versions.DeleteManyAsync(row => row.Comment.StreamerId == target.Id && row.Comment.Bvid == BVID);
        var interrupted = await QueueNextAsync();
        Assert.Null(interrupted.CommentCutoffUtc);
        await archive.WritePageAsync(interrupted, page, now, default, now);
        var update = Builders<PlatformCollectionJob>.Update;
        await jobs.UpdateOneAsync(row => row.Id == interrupted.Id, update.Set(row => row.State, "Failed")
            .Set(row => row.IsActive, false).Set(row => row.FirstCommentPageReceivedAtUtc, now));
        await jobs.UpdateOneAsync(row => row.Id == oldScan.Id, update.Set(row => row.FirstCommentPageReceivedAtUtc, oldObservation)
            .Set(row => row.FinishedAtUtc, now));

        var restarted = await QueueNextAsync();
        Assert.Null(restarted.CommentCutoffUtc);
        await jobs.UpdateOneAsync(row => row.Id == restarted.Id, update.Set(row => row.State, "Completed")
            .Set(row => row.IsActive, false).Set(row => row.FirstCommentPageReceivedAtUtc, now)
            .Set(row => row.FinishedAtUtc, now).Set(row => row.NewestCommentUtc, published));
        var incremental = await QueueNextAsync();
        Assert.Equal(published.AddDays(-1), incremental.CommentCutoffUtc);

        async Task<PlatformCollectionJob> QueueNextAsync()
        {
            time.Advance(TimeSpan.FromSeconds(11));
            await CollectVideoDirectoryAsync(service, worker, target.Id, time.GetUtcNow().UtcDateTime, video);
            await jobs.UpdateManyAsync(row => row.Kind == "VideoStatistics" && row.IsActive,
                Builders<PlatformCollectionJob>.Update.Set(row => row.IsActive, false).Set(row => row.State, "Completed")
                    .Set(row => row.FinishedAtUtc, time.GetUtcNow().UtcDateTime));
            return await jobs.Find(row => row.Kind == "VideoComments" && row.IsActive).SingleAsync();
        }
    }

    [MongoHttpFact]
    public async Task IncrementalScanStopsAfterOverlapAndRotatesPastUnavailableOldThreads()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, target) = await PrepareAsync(fixture, true);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { VideoCommentsEnabled = true };
            return value;
        });
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(row => row.Id == worker.Id,
            Builders<TranscodeWorker>.Update.Set(row => row.Capabilities.PlatformCommentExecutionVersion,
                PlatformCollectionAssignment.COMMENT_EXECUTION_VERSION));
        var initial = time.GetUtcNow().UtcDateTime;
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var threads = fixture.Context.Collection<PlatformCommentThread>(PlatformCommentThread.COLLECTION);
        var old = Enumerable.Range(1, 5).Select(i => new PlatformCommentThread
        {
            Id = $"{target.Id}:1:{i}", StreamerId = target.Id, Aid = "1", Rpid = i.ToString(), ReplyCount = 1,
            CreatedAtUtc = initial.AddDays(-i), LastAttemptedAtUtc = initial.AddDays(-10)
        }).ToArray();
        await threads.InsertManyAsync(old);

        Task Start(string batch) => jobs.InsertOneAsync(new()
        {
            Id = $"{batch}:comments:BV0000000001", Kind = "VideoComments", StreamerId = target.Id,
            StreamerUid = target.Uid.ToString(), DirectoryJobId = "directory", StatisticsBatchId = batch,
            Aid = "1", Bvid = "BV0000000001", CommentCutoffUtc = initial.AddDays(-1),
            CreatedAtUtc = time.GetUtcNow().UtcDateTime, DueAtUtc = time.GetUtcNow().UtcDateTime
        });
        async Task<PlatformCollectionAssignment> Claim()
        {
            time.Advance(TimeSpan.FromSeconds(11));
            var lease = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
            await service.CredentialsAsync(worker.Id, worker.SecretHash, lease.JobId, lease.LeaseToken, default);
            return lease;
        }
        Task Finish(PlatformCollectionAssignment lease, PlatformCommentPage? page) => service.CompleteAsync(worker.Id, worker.SecretHash,
            lease.JobId, lease.LeaseToken, page is null ? new("Unavailable", lease.Kind, time.GetUtcNow().UtcDateTime, Error: "CommentsClosed") :
                new("Complete", lease.Kind, time.GetUtcNow().UtcDateTime, Comments: page), default);

        await Start("first");
        var first = await Claim();
        var item = new PlatformCommentItem("50", "60", "甲", "历史", initial.AddDays(-3), null, null, 0, 0);
        await Finish(first, new("1", null, 1, first.PageSize, true, [item], "next:2"));
        var second = await Claim();
        Assert.Equal(2, second.Page);
        await Finish(second, new("1", null, 2, second.PageSize, true, [item with { Rpid = "51" }], "next:3"));
        Assert.Equal("Completed", (await jobs.Find(row => row.Id == first.JobId).SingleAsync()).State);
        var selected = await jobs.Find(row => row.Kind == "VideoReplies").ToListAsync();
        Assert.Equal(4, selected.Count);
        for (var i = 0; i < selected.Count; i++)
        {
            await Finish(await Claim(), null);
        }
        var failed = await threads.Find(row => row.LastAttemptedAtUtc > initial).ToListAsync();
        Assert.Equal(4, failed.Count);
        Assert.All(failed, row => Assert.Null(row.LastCheckedAtUtc));

        time.Advance(TimeSpan.FromHours(1));
        await Start("second");
        var next = await Claim();
        await Finish(next, new("1", null, 1, next.PageSize, false, []));
        var rotated = await jobs.Find(row => row.StatisticsBatchId == "second" && row.Kind == "VideoReplies").ToListAsync();
        Assert.Contains(rotated, entry => selected.All(prior => prior.RootRpid != entry.RootRpid));
    }

    [MongoHttpFact]
    public async Task NewDirectoriesCollectNewVideosWhileOlderRootOrReplyBackfillIsStillActive()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, target) = await PrepareAsync(fixture, true);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { VideoCommentsEnabled = true, VideoIntervalHours = 1 };
            return value;
        });
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        async Task<string> PublishScheduledDirectoryAsync(int count)
        {
            time.Advance(TimeSpan.FromHours(1));
            await service.TickAsync(default);
            var directory = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal("VideoDirectory", directory.Kind);
            var now = time.GetUtcNow().UtcDateTime;
            var videos = Enumerable.Range(1, count).Select(number => new PlatformVideoDirectoryItem("BV" + number.ToString("D10"),
                number.ToString(), directory.StreamerUid, "已归档投稿 " + number, now.AddDays(-number))).ToArray();
            await service.CredentialsAsync(worker.Id, worker.SecretHash, directory.JobId, directory.LeaseToken, default);
            await service.CompleteAsync(worker.Id, worker.SecretHash, directory.JobId, directory.LeaseToken,
                new("Complete", directory.Kind, now, Directory: new(1, directory.PageSize, count, videos)), default);
            await service.TickAsync(default);
            foreach (var _ in videos)
            {
                time.Advance(TimeSpan.FromSeconds(11));
                var statistics = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
                Assert.Equal("VideoStatistics", statistics.Kind);
                var video = Assert.Single(videos, row => row.Bvid == statistics.Bvid);
                await service.CompleteAsync(worker.Id, worker.SecretHash, statistics.JobId, statistics.LeaseToken,
                    new("Complete", statistics.Kind, time.GetUtcNow().UtcDateTime,
                        Video: new(video.Bvid, video.Aid, video.StreamerUid, 12, 3, 1, 2, 4)), default);
            }
            return directory.JobId;
        }

        await PublishScheduledDirectoryAsync(1);
        var original = await jobs.Find(row => row.Kind == "VideoComments").SingleAsync();
        var second = await PublishScheduledDirectoryAsync(2);
        Assert.Equal(2, await jobs.CountDocumentsAsync(row => row.DirectoryJobId == second && row.Kind == "VideoStatistics"));
        Assert.Equal("2", (await jobs.Find(row => row.DirectoryJobId == second && row.Kind == "VideoComments").SingleAsync()).Aid);

        await jobs.UpdateOneAsync(row => row.Id == original.Id,
            Builders<PlatformCollectionJob>.Update.Set(row => row.IsActive, false).Set(row => row.State, "Completed"));
        await jobs.InsertOneAsync(new()
        {
            Kind = "VideoReplies", StreamerId = original.StreamerId, StreamerUid = original.StreamerUid, DirectoryJobId = original.DirectoryJobId,
            StatisticsBatchId = original.StatisticsBatchId, Bvid = original.Bvid, Aid = original.Aid, RootRpid = "21", IsActive = true
        });
        var third = await PublishScheduledDirectoryAsync(3);
        Assert.Equal(3, await jobs.CountDocumentsAsync(row => row.DirectoryJobId == third && row.Kind == "VideoStatistics"));
        Assert.Equal("3", (await jobs.Find(row => row.DirectoryJobId == third && row.Kind == "VideoComments").SingleAsync()).Aid);
    }

    private static async Task<string> CollectVideoDirectoryAsync(PlatformCollectionService service, TranscodeWorker worker,
        string streamerId, DateTime observedAt, PlatformVideoDirectoryItem video)
    {
        await service.QueueAsync(streamerId, "Videos", default);
        var directory = Assert.IsType<PlatformCollectionAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(PlatformCollectionAssignment.VIDEO_DIRECTORY, directory.Kind);
        await service.CredentialsAsync(worker.Id, worker.SecretHash, directory.JobId, directory.LeaseToken, default);
        await service.CompleteAsync(worker.Id, worker.SecretHash, directory.JobId, directory.LeaseToken,
            new("Complete", directory.Kind, observedAt, Directory: new(1, directory.PageSize, 1, [video])), default);
        await service.TickAsync(default);
        return directory.JobId;
    }

    private static async Task AssertAutomaticVideoRotationAsync(bool parallel)
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (collection, time, worker, backlogSource) = await PrepareAsync(fixture, true);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(row => row.Id == worker.Id,
            Builders<TranscodeWorker>.Update
                .Set(row => row.Capabilities.PlatformCommentExecutionVersion, PlatformCollectionAssignment.COMMENT_EXECUTION_VERSION)
                .Set(row => row.Capabilities.ParallelPlatformCollectionVersion, PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION));
        await UpdatePolicyAsync(fixture, policy => policy with
        {
            ParallelCollectionEnabled = parallel, VideoCommentsEnabled = true, RequestIntervalSeconds = 10
        });
        var legacySource = new Streamer { Uid = 81, RoomId = 101, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        var laterSource = new Streamer { Uid = 84, RoomId = 102, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        var futureSource = new Streamer { Uid = 82, RoomId = 103, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        var manualSource = new Streamer { Uid = 83, RoomId = 104, Enabled = false, IsMonitored = false, DataCollectionEnabled = true };
        await fixture.Context.Collection<Streamer>("streamers").InsertManyAsync([legacySource, laterSource, futureSource, manualSource]);

        var initial = time.GetUtcNow().UtcDateTime;
        var jobs = fixture.Context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var legacyDirectory = new PlatformCollectionJob
        {
            Kind = PlatformCollectionAssignment.VIDEO_DIRECTORY, StreamerId = legacySource.Id, StreamerUid = legacySource.Uid.ToString(),
            Provenance = TaskProvenance.Automatic(), IsActive = false, State = "Completed", DirectoryComplete = true,
            CreatedAtUtc = initial.AddMinutes(-20), DueAtUtc = initial.AddMinutes(-20)
        };
        PlatformCollectionJob Reply(Streamer source, int root, DateTime due, TaskProvenance? provenance, string? directoryId = null) => new()
        {
            Kind = PlatformCollectionAssignment.VIDEO_REPLIES, StreamerId = source.Id, StreamerUid = source.Uid.ToString(),
            Bvid = "BV0000000001", Aid = "1", RootRpid = root.ToString(), Provenance = provenance, DirectoryJobId = directoryId,
            CreatedAtUtc = due, DueAtUtc = due
        };
        var backlog = Enumerable.Range(1, 40).Select(root => Reply(backlogSource, root,
            initial.AddMinutes(-10).AddSeconds(root), TaskProvenance.Automatic())).ToArray();
        var legacy = Reply(legacySource, 41, initial.AddMinutes(-9), null, legacyDirectory.Id);
        var later = Reply(laterSource, 42, initial.AddMinutes(-8), TaskProvenance.Automatic());
        var future = Reply(futureSource, 43, initial.AddMinutes(5), TaskProvenance.Automatic());
        await jobs.InsertManyAsync([legacyDirectory, .. backlog, legacy, later, future]);

        async Task RunTurnAsync(PlatformCollectionJob expected, bool usePermit)
        {
            var lease = Assert.IsType<PlatformCollectionAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal(expected.Id, lease.JobId);
            Assert.Equal(expected.StreamerUid, lease.StreamerUid);
            Assert.Equal(expected.Page, lease.Page);
            Assert.Equal(usePermit, lease.RequiresRequestPermit);
            Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            await collection.CompleteAsync(worker.Id, worker.SecretHash, lease.JobId, lease.LeaseToken,
                new("Unavailable", lease.Kind, time.GetUtcNow().UtcDateTime, Error: "VisibilityUnavailable"), default);
            time.Advance(TimeSpan.FromSeconds(11));
        }

        await RunTurnAsync(backlog[0], parallel);
        var manual = Reply(manualSource, 44, initial.AddMinutes(-11), TaskProvenance.User("rotation-test", "Rotation test"));
        await jobs.InsertOneAsync(manual);
        await RunTurnAsync(manual, false);

        collection = ActivatorUtilities.CreateInstance<PlatformCollectionService>(fixture.App.Services, time);
        await RunTurnAsync(legacy, parallel);
        await RunTurnAsync(later, parallel);
        await RunTurnAsync(backlog[1], parallel);
        await RunTurnAsync(backlog[2], parallel);
        Assert.Equal("Queued", (await jobs.Find(row => row.Id == future.Id).SingleAsync()).State);
    }

    private static TranscodeWorker CollectionWorker(bool parallel = true, bool videos = false, string? secret = null) => new()
    {
        Kind = "Analytics", SecretHash = TranscodeWorkerService.SecretHash(secret ?? TranscodeWorkerService.NewSecret()),
        Capabilities = new()
        {
            PlatformCollectionExecutionVersion = PlatformCollectionAssignment.EXECUTION_VERSION,
            PlatformFollowerExecutionVersion = videos ? 0 : PlatformCollectionAssignment.EXECUTION_VERSION,
            PlatformVideoExecutionVersion = videos ? PlatformCollectionAssignment.EXECUTION_VERSION : 0,
            GuardRosterExecutionVersion = GuardRosterAssignment.EXECUTION_VERSION,
            ParallelPlatformCollectionVersion = parallel ? PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION : 0
        }
    };

    private static Task UpdatePolicyAsync(HttpServerFixture fixture, Func<PlatformCollectionSettings, PlatformCollectionSettings> update) =>
        fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = update(value.EffectiveDataCollection());
            return value;
        });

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
            services.GetRequiredService<AudienceMedalCollectionService>(), services.GetRequiredService<VideoCommentArchive>(), services.GetRequiredService<ILogger<PlatformCollectionService>>());
        return (collection, time, worker, target);
    }
}
