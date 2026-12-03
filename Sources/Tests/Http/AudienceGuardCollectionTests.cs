using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Bilibili;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证榜单分页完整发布、故障重放、全站租约与自动采集触发。</summary>
public sealed class AudienceGuardCollectionTests
{
    [MongoHttpFact]
    public async Task PublishesOnlyCompleteDistinctRosterAndReplaysPersistedPageIdempotently()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, _) = await PrepareAsync(fixture);
        await service.TickAsync(default);
        var first = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        await service.CompleteAsync(worker.Id, worker.SecretHash, first.SnapshotId, first.LeaseToken,
            new("Complete", 1, 2, 35, Enumerable.Range(1, 33).Select(Member).ToArray()), default);
        var snapshots = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var pending = await snapshots.Find(row => row.Id == first.SnapshotId).SingleAsync();
        Assert.Equal("Running", pending.State);
        Assert.Null(pending.PublishedAtUtc);
        Assert.Equal(33, pending.MemberCount);
        Assert.NotNull(pending.CollectionStartedAtUtc);
        Assert.Equal(1, pending.CompletedPages);
        Assert.Equal(2, pending.TotalPages);
        Assert.Equal("Running", PlatformCollectionTaskStages.Summarize(pending)[1].State);
        Assert.Null(pending.CollectionWaitReason);
        time.Advance(TimeSpan.FromSeconds(11));
        var second = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(first.SnapshotId, second.SnapshotId);
        Assert.Equal(2, second.Page);
        await fixture.Context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION).InsertOneAsync(new()
        {
            Id = second.SnapshotId + ":35", SnapshotId = second.SnapshotId, Uid = "35", UserName = "user35",
            GuardLevel = 3, AccompanyDays = 35, Rank = 35
        });
        var result = new GuardRosterPage("Complete", 2, 2, 35,
            [Member(1) with { UserName = "", AvatarUrl = null }, Member(2), Member(3), Member(34), Member(35)]);
        await service.CompleteAsync(worker.Id, worker.SecretHash, second.SnapshotId, second.LeaseToken, result, default);
        await service.CompleteAsync(worker.Id, worker.SecretHash, second.SnapshotId, second.LeaseToken, result, default);
        var published = await snapshots.Find(row => row.Id == first.SnapshotId).SingleAsync();
        Assert.Equal("Published", published.State);
        Assert.False(published.IsActive);
        Assert.Equal(35, published.MemberCount);
        Assert.NotNull(published.PublishedAtUtc);
        Assert.Equal(published.FinishedAtUtc, published.PublishedAtUtc);
        Assert.Equal(pending.CollectionStartedAtUtc, published.CollectionStartedAtUtc);
        Assert.NotNull(published.PublishingStartedAtUtc);
        Assert.Equal(2, published.CompletedPages);
        Assert.All(PlatformCollectionTaskStages.Summarize(published), stage => Assert.Equal("Completed", stage.State));
        var savedMember = await fixture.Context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION)
            .Find(row => row.SnapshotId == published.Id && row.Uid == "1").SingleAsync();
        Assert.Equal("user1", savedMember.UserName);
        Assert.Equal(Member(1).AvatarUrl, savedMember.AvatarUrl);
        Assert.Equal(35, await fixture.Context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION)
            .CountDocumentsAsync(row => row.SnapshotId == published.Id));
        await service.TickAsync(default);
        Assert.Equal(1, await snapshots.CountDocumentsAsync(FilterDefinition<AudienceGuardSnapshot>.Empty));
        time.Advance(TimeSpan.FromHours(1));
        await service.TickAsync(default);
        Assert.Equal(2, await snapshots.CountDocumentsAsync(FilterDefinition<AudienceGuardSnapshot>.Empty));
    }

    [MongoHttpFact]
    public async Task KeepsPreviousPublishedSnapshotWhenLaterPageFailsOrIsIncomplete()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, target) = await PrepareAsync(fixture);
        var snapshots = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var historical = new AudienceGuardSnapshot
        {
            StreamerId = target.Id, RoomId = target.RoomId, StreamerUid = "7", State = "Published", IsActive = false,
            ObservedAtUtc = time.GetUtcNow().UtcDateTime.AddDays(-1), FinishedAtUtc = time.GetUtcNow().UtcDateTime.AddDays(-1),
            PublishedAtUtc = time.GetUtcNow().UtcDateTime.AddDays(-1), MemberCount = 1, ExpectedCount = 1
        };
        await snapshots.InsertOneAsync(historical);
        await service.TickAsync(default);
        var first = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        await service.CompleteAsync(worker.Id, worker.SecretHash, first.SnapshotId, first.LeaseToken,
            new("Complete", 1, 2, 2, [Member(1)]), default);
        time.Advance(TimeSpan.FromSeconds(11));
        var last = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        await service.CompleteAsync(worker.Id, worker.SecretHash, last.SnapshotId, last.LeaseToken,
            new("Complete", 2, 2, 2, [Member(1)]), default);
        var failed = await snapshots.Find(row => row.Id == last.SnapshotId).SingleAsync();
        Assert.Equal("Failed", failed.State);
        Assert.Equal("IncompleteRoster", failed.Error);
        Assert.Null(failed.PublishedAtUtc);
        Assert.Equal(1, failed.CompletedPages);
        Assert.Equal(new[] { "Completed", "Failed", "Skipped" }, PlatformCollectionTaskStages.Summarize(failed).Select(stage => stage.State));
        Assert.Equal(historical.Id, (await snapshots.Find(row => row.State == "Published").SingleAsync()).Id);
    }

    [MongoHttpFact]
    public async Task SharesRequestGateRejectsStaleLeasesAndRevokesDisabledWorkers()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, _) = await PrepareAsync(fixture);
        await service.TickAsync(default);
        var first = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Null(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        var medals = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        Assert.Null(await medals.ClaimAsync(worker.Id, worker.SecretHash, default));
        time.Advance(TimeSpan.FromMinutes(3));
        var reclaimed = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.NotEqual(first.LeaseToken, reclaimed.LeaseToken);
        var empty = new GuardRosterPage("Complete", 1, 1, 0, []);
        var stale = await Assert.ThrowsAsync<InfrastructureException>(() =>
            service.CompleteAsync(worker.Id, worker.SecretHash, first.SnapshotId, first.LeaseToken, empty, default));
        Assert.Equal(409, stale.StatusCode);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(row => row.Id == worker.Id,
            Builders<TranscodeWorker>.Update.Set(row => row.Enabled, false));
        var revoked = await Assert.ThrowsAsync<InfrastructureException>(() =>
            service.CompleteAsync(worker.Id, worker.SecretHash, reclaimed.SnapshotId, reclaimed.LeaseToken, empty, default));
        Assert.Equal(401, revoked.StatusCode);
    }

    [MongoHttpFact]
    public async Task EmptyRosterIsPublishedAndRecordingStartMergesRecentSuccess()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, target) = await PrepareAsync(fixture);
        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(row => row.Id == target.Id,
            Builders<Streamer>.Update.Set(row => row.State, "Waiting"));
        await service.TickAsync(default);
        var first = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        await service.CompleteAsync(worker.Id, worker.SecretHash, first.SnapshotId, first.LeaseToken,
            new("Complete", 1, 1, 0, []), default);
        var snapshots = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        Assert.Equal("Published", (await snapshots.Find(row => row.Id == first.SnapshotId).SingleAsync()).State);
        time.Advance(TimeSpan.FromMinutes(10));
        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(row => row.Id == target.Id,
            Builders<Streamer>.Update.Set(row => row.State, "Recording"));
        await service.TickAsync(default);
        Assert.Equal(1, await snapshots.CountDocumentsAsync(FilterDefinition<AudienceGuardSnapshot>.Empty));
        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(row => row.Id == target.Id,
            Builders<Streamer>.Update.Set(row => row.State, "Waiting"));
        await service.TickAsync(default);
        time.Advance(TimeSpan.FromMinutes(6));
        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(row => row.Id == target.Id,
            Builders<Streamer>.Update.Set(row => row.State, "Recording"));
        await service.TickAsync(default);
        Assert.Equal(2, await snapshots.CountDocumentsAsync(FilterDefinition<AudienceGuardSnapshot>.Empty));
    }

    [MongoHttpFact]
    public async Task HonorsPlatformRetryAfterAndResumesTheSamePage()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (service, time, worker, _) = await PrepareAsync(fixture);
        var workers = fixture.Context.Collection<TranscodeWorker>("transcodeWorkers");
        await workers.UpdateOneAsync(row => row.Id == worker.Id, Builders<TranscodeWorker>.Update
            .Set(row => row.Capabilities.GuardRosterExecutionVersion, 0));
        await service.TickAsync(default);
        var unsupported = await Assert.ThrowsAsync<InfrastructureException>(() =>
            service.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(401, unsupported.StatusCode);
        await workers.UpdateOneAsync(row => row.Id == worker.Id, Builders<TranscodeWorker>.Update
            .Set(row => row.Capabilities.GuardRosterExecutionVersion, GuardRosterAssignment.EXECUTION_VERSION));

        var first = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        await service.CompleteAsync(worker.Id, worker.SecretHash, first.SnapshotId, first.LeaseToken,
            new("RateLimited", 1, null, null, [], RetryAfterSeconds: 120), default);
        time.Advance(TimeSpan.FromSeconds(119));
        Assert.Null(await service.ClaimAsync(worker.Id, worker.SecretHash, default));

        time.Advance(TimeSpan.FromSeconds(1));
        var retry = Assert.IsType<GuardRosterAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(first.SnapshotId, retry.SnapshotId);
        Assert.Equal(first.Page, retry.Page);
        await service.CompleteAsync(worker.Id, worker.SecretHash, retry.SnapshotId, retry.LeaseToken,
            new("Complete", 1, 1, 0, []), default);
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        Assert.Equal(0, (await clock.Find(row => row.Id == "global").SingleAsync()).RateLimitedAttempts);
    }

    [MongoHttpFact]
    public async Task GuardCronUsesOneLocalWindowAndSwitchesToTheRecordingRule()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var (guards, time, worker, target) = await PrepareAsync(fixture);
        var origin = new DateTime(2026, 12, 3, 0, 4, 0, DateTimeKind.Utc);
        time.Advance(origin - time.GetUtcNow().UtcDateTime);
        var services = fixture.App.Services;
        var settings = services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(configuration =>
        {
            configuration.TimeZone = "Asia/Tokyo";
            configuration.DataCollection = configuration.EffectiveDataCollection() with
            {
                GuardCron = "5 9 * * *", GuardRecordingCron = "20 9 * * *"
            };
            return configuration;
        });
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        var snapshots = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var platform = new PlatformCollectionService(fixture.Context, settings, services.GetRequiredService<IAppPaths>(), time,
            services.GetRequiredService<BilibiliService>(), guards, services.GetRequiredService<AudienceMedalCollectionService>(),
            services.GetRequiredService<VideoCommentArchive>(), services.GetRequiredService<ILogger<PlatformCollectionService>>());

        async Task SetRecordingAsync(bool active) => await streamers.UpdateOneAsync(row => row.Id == target.Id,
            Builders<Streamer>.Update.Set(row => row.State, active ? "Recording" : "Waiting"));
        async Task<DateTime?> DueAsync() => (await platform.ReadStatusAsync(target.Id, default)).Kinds.Single(item => item.Kind == "Guards").DueAtUtc;
        Task<long> CountAsync() => snapshots.CountDocumentsAsync(row => row.RoomId == target.RoomId);
        void SetClock(DateTime utc) => time.Advance(utc - time.GetUtcNow().UtcDateTime);
        async Task CompleteAsync()
        {
            var work = Assert.IsType<GuardRosterAssignment>(await guards.ClaimAsync(worker.Id, worker.SecretHash, default));
            await guards.CompleteAsync(worker.Id, worker.SecretHash, work.SnapshotId, work.LeaseToken, new("Complete", 1, 1, 0, []), default);
        }

        await SetRecordingAsync(false);
        Assert.Equal(origin.AddMinutes(1), await DueAsync());
        await guards.TickAsync(default);
        Assert.Equal(0, await CountAsync());
        time.Advance(TimeSpan.FromMinutes(2));
        await guards.TickAsync(default);
        Assert.Equal(0, await CountAsync());
        await platform.QueueAsync(target.Id, "Guards", default);
        await CompleteAsync();
        Assert.Equal(1, await CountAsync());

        var regular = origin.AddDays(1).AddMinutes(1);
        SetClock(regular.AddSeconds(3));
        await guards.TickAsync(default);
        await CompleteAsync();
        Assert.Equal(2, await CountAsync());
        var restarted = new AudienceGuardCollectionService(fixture.Context, settings, services.GetRequiredService<IAppPaths>(), time);
        SetClock(regular.AddSeconds(30));
        await restarted.TickAsync(default);
        Assert.Equal(2, await CountAsync());

        await SetRecordingAsync(true);
        var during = regular.AddMinutes(15);
        Assert.Equal(during, await DueAsync());
        await restarted.TickAsync(default);
        Assert.Equal(2, await CountAsync());
        SetClock(during.AddSeconds(2));
        await restarted.TickAsync(default);
        Assert.Equal(3, await CountAsync());

        SetClock(during.AddDays(1).AddSeconds(2));
        await restarted.TickAsync(default);
        Assert.Equal(3, await CountAsync());
        await CompleteAsync();
        time.Advance(TimeSpan.FromSeconds(30));
        await restarted.TickAsync(default);
        Assert.Equal(3, await CountAsync());

        await SetRecordingAsync(false);
        Assert.Equal(regular.AddDays(2), await DueAsync());
        await restarted.TickAsync(default);
        await settings.UpdateAsync(configuration =>
        {
            configuration.DataCollection = configuration.EffectiveDataCollection() with { GuardRecordingCron = null };
            return configuration;
        });
        time.Advance(TimeSpan.FromMinutes(16));
        await SetRecordingAsync(true);
        await restarted.TickAsync(default);
        Assert.Equal(4, await CountAsync());
    }

    private static GuardRosterMember Member(int uid) => new(uid.ToString(), "user" + uid, 3, uid, uid,
        $"https://i0.hdslb.com/bfs/face/{uid}.jpg");

    private static async Task<(AudienceGuardCollectionService Service, BandwidthTestTimeProvider Time,
        TranscodeWorker Worker, Streamer Target)> PrepareAsync(HttpServerFixture fixture)
    {
        await fixture.InstallAsync();
        foreach (var hosted in fixture.App.Services.GetServices<IHostedService>().OfType<AudienceGuardCollector>())
        {
            await hosted.StopAsync(default);
        }
        var settings = fixture.App.Services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(configuration =>
        {
            configuration.DataCollection = configuration.EffectiveDataCollection() with { GuardCron = null, GuardRecordingCron = null };
            return configuration;
        });
        var time = new BandwidthTestTimeProvider();
        time.Advance(DateTime.UtcNow - DateTime.UnixEpoch);
        var worker = new TranscodeWorker
        {
            Kind = "Analytics", SecretHash = TranscodeWorkerService.SecretHash("fixture"),
            Capabilities = new() { GuardRosterExecutionVersion = 1, AudienceMedalExecutionVersion = 2 }
        };
        var target = new Streamer
        {
            RoomId = 100, Uid = 7, Name = "streamer", State = "Recording",
            Enabled = false, IsMonitored = false, DataCollectionEnabled = true
        };
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(target);
        return (new(fixture.Context, settings,
            fixture.App.Services.GetRequiredService<IAppPaths>(), time), time, worker, target);
    }
}
