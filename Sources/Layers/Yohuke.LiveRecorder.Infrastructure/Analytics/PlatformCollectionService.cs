using System.Globalization;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Bilibili;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>管理可恢复的平台资料采集、节点租约与已发布目录。</summary>
public sealed partial class PlatformCollectionService(IMongoContext context, ISettingsStore settings, IAppPaths paths,
    TimeProvider time, BilibiliService bilibili, AudienceGuardCollectionService guards, AudienceMedalCollectionService medals,
    VideoCommentArchive commentArchive, ILogger<PlatformCollectionService> logger)
{
    private const string FOLLOWERS = PlatformCollectionAssignment.FOLLOWERS;
    private const string VIDEO_DIRECTORY = PlatformCollectionAssignment.VIDEO_DIRECTORY;
    private const string VIDEO_STATISTICS = PlatformCollectionAssignment.VIDEO_STATISTICS;
    private const string VIDEO_COMMENTS = PlatformCollectionAssignment.VIDEO_COMMENTS;
    private const string VIDEO_REPLIES = PlatformCollectionAssignment.VIDEO_REPLIES;
    private const int PAGE_SIZE = 30;
    private const int MAX_PAGES = 1000;
    private const int MAX_ATTEMPTS = 3;
    private const string COLLECTION_CLOCK = "audience_medal_clock";
    private static readonly TimeSpan ClaimDuration = TimeSpan.FromMinutes(2);
    private static readonly UpdateDefinitionBuilder<PlatformCollectionJob> JobUpdate = Builders<PlatformCollectionJob>.Update;
    private static readonly FilterDefinitionBuilder<PlatformCollectionJob> JobFilter = Builders<PlatformCollectionJob>.Filter;
    private static readonly UpdateDefinitionBuilder<AudienceMedalClock> ClockUpdate = Builders<AudienceMedalClock>.Update;
    private bool indexed;

    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private IMongoCollection<PlatformCollectionJob> Jobs => context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
    private IMongoCollection<PlatformVideo> Videos => context.Collection<PlatformVideo>(PlatformVideo.COLLECTION);
    private IMongoCollection<PlatformVideoStatisticsSnapshot> Statistics => context.Collection<PlatformVideoStatisticsSnapshot>(PlatformVideoStatisticsSnapshot.COLLECTION);
    private IMongoCollection<PlatformFollowerSnapshot> Followers => context.Collection<PlatformFollowerSnapshot>(PlatformFollowerSnapshot.COLLECTION);
    private IMongoCollection<AudienceMedalClock> Clock => context.Collection<AudienceMedalClock>(COLLECTION_CLOCK);
    private IMongoCollection<Streamer> Streamers => context.Collection<Streamer>("streamers");
    private IMongoCollection<TranscodeWorker> Workers => context.Collection<TranscodeWorker>("transcodeWorkers");

    /// <summary>校验共享采集配置所选节点与账号。</summary>
    public async Task ValidateSettingsAsync(PlatformCollectionSettings proposed, PlatformCollectionSettings current, CancellationToken ct)
    {
        if (!proposed.IsValid())
        {
            throw Invalid();
        }
        if (proposed.AccountId != current.AccountId)
        {
            await medals.ValidateAccountAsync(proposed.AccountId, ct);
        }
        if (proposed.WorkerId is { } id && (id != current.WorkerId || proposed.MedalsEnabled != current.MedalsEnabled ||
            proposed.GuardsEnabled != current.GuardsEnabled || proposed.FollowersEnabled != current.FollowersEnabled ||
            proposed.VideosEnabled != current.VideosEnabled || proposed.VideoCommentsEnabled != current.VideoCommentsEnabled))
        {
            var worker = await Workers.Find(row => row.Id == id && row.Kind == "Analytics" && row.Enabled).FirstOrDefaultAsync(ct);
            if (worker is null ||
                proposed.MedalsEnabled && worker.Capabilities.AudienceMedalExecutionVersion < AudienceMedalAssignment.MIN_EXECUTION_VERSION ||
                proposed.GuardsEnabled && worker.Capabilities.GuardRosterExecutionVersion < GuardRosterAssignment.EXECUTION_VERSION ||
                proposed.FollowersEnabled && !Supports(worker, FOLLOWERS) ||
                proposed.VideosEnabled && (!Supports(worker, VIDEO_DIRECTORY) || proposed.VideoCommentsEnabled && !Supports(worker, VIDEO_COMMENTS)))
            {
                throw Invalid();
            }
        }
    }

    /// <summary>独立开启或关闭该主播的平台采集，保留已发布资料。</summary>
    public async Task<PlatformCollectionStatus> SetEnabledAsync(string streamerId, bool enabled, CancellationToken ct)
    {
        await UpdateTargetCollectionAsync(streamerId, enabled, null, ct);
        return await ReadStatusAsync(streamerId, ct);
    }

    /// <summary>在恢复采集目标时原子保存平台开关和主播配置，并处理已有平台队列。</summary>
    public async Task<Streamer> UpdateTargetCollectionAsync(string streamerId, bool enabled,
        UpdateDefinition<Streamer>? targetUpdate, CancellationToken ct)
    {
        await using var command = await CommandLockAsync(ct);
        var fields = Builders<Streamer>.Update;
        var platform = fields.Set(row => row.DataCollectionEnabled, enabled);
        var target = await Streamers.FindOneAndUpdateAsync(row => row.Id == streamerId,
            targetUpdate is null ? platform : fields.Combine(targetUpdate, platform),
            new FindOneAndUpdateOptions<Streamer> { ReturnDocument = ReturnDocument.After }, ct) ?? throw Missing();
        if (!enabled)
        {
            var cancelledAt = Now;
            await Jobs.UpdateManyAsync(row => row.StreamerId == streamerId && row.IsActive,
                JobUpdate.Set(row => row.IsActive, false).Set(row => row.State, "Cancelled").Set(row => row.FinishedAtUtc, cancelledAt),
                cancellationToken: ct);
            await CancelStatisticsDispatchAsync(streamerId, cancelledAt, ct);
        }
        return target;
    }

    /// <summary>修改单个采集项的自动触发偏好。</summary>
    public async Task<PlatformCollectionStatus> SetAutomaticAsync(string streamerId, string kind, bool enabled, CancellationToken ct)
    {
        kind = NormalizeKind(kind);
        var fields = Builders<Streamer>.Update;
        var update = kind switch
        {
            "Medals" => fields.Set(row => row.AutomaticCollection.Medals, enabled),
            "Guards" => fields.Set(row => row.AutomaticCollection.Guards, enabled),
            FOLLOWERS => fields.Set(row => row.AutomaticCollection.Followers, enabled),
            VIDEO_DIRECTORY => fields.Set(row => row.AutomaticCollection.VideoDirectory, enabled),
            VIDEO_STATISTICS => fields.Set(row => row.AutomaticCollection.VideoStatistics, enabled),
            _ => throw Invalid()
        };
        await using (await CommandLockAsync(ct))
        {
            var result = await Streamers.UpdateOneAsync(row => row.Id == streamerId, update, cancellationToken: ct);
            if (result.MatchedCount == 0)
            {
                throw Missing();
            }
            if (kind == VIDEO_STATISTICS && !enabled)
            {
                await Jobs.UpdateManyAsync(PublishedDirectories(streamerId, null) &
                    JobFilter.Where(row => row.StatisticsBatchId == null && row.StatisticsScheduledAtUtc == null),
                    JobUpdate.Set(row => row.AutomaticStatisticsSkipped, true), cancellationToken: ct);
            }
        }
        return await ReadStatusAsync(streamerId, ct);
    }

    /// <summary>返回指定主播的各类采集近况。</summary>
    public async Task<PlatformCollectionStatus> ReadStatusAsync(string streamerId, CancellationToken ct)
    {
        var streamer = await RequireStreamerAsync(streamerId, ct);
        var configuration = await settings.GetAsync(ct);
        var policy = configuration.EffectiveDataCollection();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(configuration.TimeZone);
        var enabled = streamer.DataCollectionEnabled == true;
        var automatic = streamer.AutomaticCollection;
        var guard = await guards.ReadStreamerStatusAsync(streamerId, ct);
        var medal = await medals.ReadStreamerStatusAsync(streamerId, ct);
        var guardAt = await guards.ReadLastCompletedAtAsync(streamerId, ct);
        var guardDuringRecording = AudienceGuardCollectionService.UsesRecordingSchedule(streamer, policy);
        var guardSchedule = guardDuringRecording ? policy.GuardRecordingCron : policy.GuardCron;
        var guardInterval = guardDuringRecording
            ? TimeSpan.FromMinutes(policy.GuardRecordingIntervalMinutes) : TimeSpan.FromHours(policy.GuardIntervalHours);
        var guardNext = guardSchedule is null ? guardAt + guardInterval :
            PlatformCollectionCron.GetNextOccurrenceUtc(guardSchedule, Now, zone);
        var kinds = new List<PlatformCollectionKindStatus>
        {
            new("Medals", enabled && policy.MedalsEnabled ? medal?.State ?? "Idle" : "Disabled", null, medal?.FinishedAtUtc, medal?.Error)
                { AutomaticEnabled = automatic.Medals },
            new("Guards", enabled && policy.GuardsEnabled ? guard?.State ?? "Idle" : "Disabled",
                enabled && policy.GuardsEnabled && automatic.Guards ? guardNext : null, guardAt, guard?.Error)
                { AutomaticEnabled = automatic.Guards }
        };
        foreach (var kind in new[] { FOLLOWERS, VIDEO_DIRECTORY, VIDEO_STATISTICS })
        {
            var filter = JobFilter.Where(row => row.StreamerId == streamerId && row.Kind == kind);
            var job = await Jobs.Find(filter & JobFilter.Eq(row => row.IsActive, true)).SortBy(row => row.DueAtUtc).FirstOrDefaultAsync(ct)
                ?? await Jobs.Find(filter).SortByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
            var observed = await Jobs.Find(filter & JobFilter.Ne(row => row.ObservedAtUtc, null) &
                    JobFilter.In(row => row.State, ["Completed", "Unavailable"]))
                .SortByDescending(row => row.ObservedAtUtc).Project(row => row.ObservedAtUtc).FirstOrDefaultAsync(ct);
            var cron = kind == FOLLOWERS ? policy.FollowerCron : policy.VideoCron;
            var allowed = enabled && KindEnabled(policy, kind);
            var auto = kind switch
            {
                FOLLOWERS => automatic.Followers,
                VIDEO_DIRECTORY => automatic.VideoDirectory,
                _ => automatic.VideoStatistics
            };
            var next = job?.IsActive == true ? job.DueAtUtc : cron is null ? job?.FinishedAtUtc + Interval(policy, kind)
                : PlatformCollectionCron.GetNextOccurrenceUtc(cron, Now, zone);
            kinds.Add(new(kind, allowed ? job?.State ?? "Idle" : "Disabled", allowed && auto ? next : null, observed, job?.Error)
                { AutomaticEnabled = auto });
        }
        return new(enabled, kinds.ToArray());
    }

    /// <summary>去重安排一个手动刷新批次，沿用共享租约、账号与节流。</summary>
    public async Task<PlatformCollectionKindStatus> QueueAsync(string streamerId, string kind, CancellationToken ct, TaskProvenance? provenance = null)
    {
        kind = NormalizeKind(kind);
        await using var guard = await CommandLockAsync(ct);
        var streamer = await RequireStreamerAsync(streamerId, ct);
        var policy = await PolicyAsync(ct);
        if (streamer.DataCollectionEnabled != true || streamer.Uid <= 0 || !KindEnabled(policy, kind))
        {
            throw Invalid(409);
        }
        if (kind == "Guards")
        {
            var roster = (await guards.QueueStreamerUnderLockAsync(streamer, null, ct, provenance)).Job ?? throw Invalid(409);
            return new(kind, roster.State, null, roster.FinishedAtUtc, roster.Error);
        }
        if (kind == "Medals")
        {
            var (medal, _) = await medals.QueueStreamerUnderLockAsync(streamerId, policy, null, ct, provenance?.InitiatorUserId);
            if (medal is null)
            {
                throw new InfrastructureException(MessageCode.AUDIENCE_MEDAL_SESSION_UNAVAILABLE, 409);
            }
            return new(kind, medal.State, null, medal.FinishedAtUtc, medal.Error);
        }
        await EnsureIndexesAsync(ct);
        if (kind == VIDEO_STATISTICS)
        {
            var directory = await ReadPublishedDirectoryAsync(streamerId, ct) ?? throw Invalid(409);
            if (directory.StreamerUid != streamer.Uid.ToString(CultureInfo.InvariantCulture))
            {
                throw Invalid(409);
            }
            if (directory.ItemCount == 0)
            {
                return new(kind, "Completed", null, null, null);
            }
            await EnqueueStatisticsAsync(directory, ct);
            return new(kind, "Queued", Now, null, null);
        }
        var (job, _) = await QueueJobAsync(streamer, kind, policy, ct, provenance);
        return new(kind, job.State, job.DueAtUtc, job.ObservedAtUtc, job.Error);
    }

    /// <summary>读取主播最近已完整发布的视频目录批次。</summary>
    public Task<PlatformCollectionJob?> ReadPublishedDirectoryAsync(string streamerId, CancellationToken ct, DateTime? asOfUtc = null) =>
        Jobs.Find(PublishedDirectories(streamerId, asOfUtc))
            .SortByDescending(row => row.ObservedAtUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct)!;

    internal static FilterDefinition<PlatformCollectionJob> PublishedDirectories(string streamerId, DateTime? asOfUtc) =>
        JobFilter.Ne(row => row.ArchiveDataPurged, true) & JobFilter.Where(row => row.StreamerId == streamerId && row.Kind == VIDEO_DIRECTORY &&
            row.State == "Completed" && row.DirectoryComplete && (asOfUtc == null || row.FinishedAtUtc <= asOfUtc));

    internal async Task TickAsync(CancellationToken ct)
    {
        var configuration = await settings.GetAsync(ct);
        var policy = configuration.EffectiveDataCollection();
        await using var guard = await CommandLockAsync(ct);
        if (!KindEnabled(policy, VIDEO_COMMENTS))
        {
            await Jobs.UpdateManyAsync(row => row.IsActive && (row.Kind == VIDEO_COMMENTS || row.Kind == VIDEO_REPLIES),
                JobUpdate.Set(row => row.State, "Cancelled").Set(row => row.IsActive, false)
                    .Set(row => row.FinishedAtUtc, Now).Set(row => row.Error, "SourceUnavailable"), cancellationToken: ct);
        }
        if (!policy.FollowersEnabled && !policy.VideosEnabled)
        {
            return;
        }
        await EnsureIndexesAsync(ct);
        var now = Now;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(configuration.TimeZone);
        var followerSlot = policy.FollowerCron is { } followers ? PlatformCollectionCron.GetCurrentOccurrenceUtc(followers, now, zone) : null;
        var videoSlot = policy.VideoCron is { } videos ? PlatformCollectionCron.GetCurrentOccurrenceUtc(videos, now, zone) : null;
        using var cursor = await Streamers.Find(row => row.DataCollectionEnabled == true && row.Uid > 0).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var streamer in cursor.Current)
            {
                var automatic = streamer.AutomaticCollection;
                if (policy.FollowersEnabled && automatic.Followers && (policy.FollowerCron is null || followerSlot.HasValue))
                {
                    await ScheduleAsync(streamer, FOLLOWERS, policy, followerSlot, ct);
                }
                if (policy.VideosEnabled)
                {
                    if (automatic.VideoDirectory && (policy.VideoCron is null || videoSlot.HasValue))
                    {
                        await ScheduleAsync(streamer, VIDEO_DIRECTORY, policy, videoSlot, ct);
                    }
                    var directory = await ReadPublishedDirectoryAsync(streamer.Id, ct);
                    if (directory is { StatisticsDispatchCancelledAtUtc: null } &&
                        long.TryParse(directory.StreamerUid, NumberStyles.None, CultureInfo.InvariantCulture,
                        out var uid) && uid == streamer.Uid && (directory.StatisticsBatchId is not null ||
                            automatic.VideoStatistics && StatisticsDue(directory, automatic.VideoDirectory,
                                policy, now, videoSlot)))
                    {
                        await EnqueueStatisticsAsync(directory, ct);
                    }
                    await ResumeStatisticsAsync(streamer, directory?.Id, automatic.VideoStatistics, ct);
                }
            }
        }
    }

    private static bool StatisticsDue(PlatformCollectionJob directory, bool collectDirectory, PlatformCollectionSettings policy,
        DateTime now, DateTime? cronSlot)
    {
        if (directory.StatisticsScheduledAtUtc is not { } last)
        {
            return !directory.AutomaticStatisticsSkipped || !collectDirectory && (policy.VideoCron is null || cronSlot.HasValue);
        }
        return policy.VideoCron is null ? last <= now.AddHours(-policy.VideoIntervalHours)
            : !collectDirectory && cronSlot is { } slot && last < slot;
    }

    private async Task ScheduleAsync(Streamer streamer, string kind, PlatformCollectionSettings policy, DateTime? cronSlot, CancellationToken ct)
    {
        var latest = await Jobs.Find(row => row.StreamerId == streamer.Id && row.Kind == kind)
            .SortByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        if (latest is not null)
        {
            var alreadyCovered = cronSlot is { } occurrence
                ? latest.CreatedAtUtc >= occurrence || latest.FinishedAtUtc >= occurrence
                : latest.FinishedAtUtc is not { } finished || finished + Interval(policy, kind) > Now;
            if (latest.IsActive || alreadyCovered)
            {
                return;
            }
        }
        await QueueJobAsync(streamer, kind, policy, ct, TaskProvenance.Automatic());
    }

    private async Task<(PlatformCollectionJob Job, bool Queued)> QueueJobAsync(Streamer streamer, string kind,
        PlatformCollectionSettings policy, CancellationToken ct, TaskProvenance? provenance, DateTime? refreshStartedAt = null)
    {
        var pending = JobFilter.Where(row => row.IsActive);
        if (refreshStartedAt is { } since)
        {
            pending |= JobFilter.Where(row => row.State == "Completed" && row.FinishedAtUtc >= since);
        }
        var existing = await Jobs.Find(JobFilter.Where(row => row.StreamerId == streamer.Id && row.Kind == kind) & pending).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            return (existing, false);
        }
        var now = Now;
        var job = new PlatformCollectionJob
        {
            StreamerId = streamer.Id, StreamerUid = streamer.Uid.ToString(CultureInfo.InvariantCulture),
            Kind = kind, CreatedAtUtc = now, DueAtUtc = now, Provenance = provenance,
            CollectVideoComments = kind == VIDEO_DIRECTORY && policy.VideoCommentsEnabled,
            VideoFromUtc = kind == VIDEO_DIRECTORY && policy.VideoLookbackDays is { } days ? now.AddDays(-days) : null
        };
        await Jobs.InsertOneAsync(job, cancellationToken: ct);
        return (job, true);
    }

    private async Task EnsureIndexesAsync(CancellationToken ct)
    {
        if (indexed)
        {
            return;
        }
        var jobKeys = Builders<PlatformCollectionJob>.IndexKeys;
        await Jobs.Indexes.CreateManyAsync([
            new(jobKeys.Ascending(row => row.StreamerId).Ascending(row => row.Kind).Descending(row => row.CreatedAtUtc)),
            new(jobKeys.Ascending(row => row.StreamerId).Ascending(row => row.Kind).Ascending(row => row.State).Ascending(row => row.Aid)),
            new(jobKeys.Ascending(row => row.DirectoryJobId).Ascending(row => row.Kind).Ascending(row => row.StatisticsBatchId)),
            new(jobKeys.Ascending(row => row.StreamerId).Ascending(row => row.Kind).Ascending(row => row.IsActive).Ascending(row => row.Bvid)),
            new(jobKeys.Ascending(row => row.IsActive).Ascending(row => row.DueAtUtc).Ascending(row => row.CreatedAtUtc))
        ], ct);
        await Videos.Indexes.CreateOneAsync(new CreateIndexModel<PlatformVideo>(Builders<PlatformVideo>.IndexKeys
            .Ascending(row => row.DirectoryJobId).Descending(row => row.PublishedAtUtc).Descending(row => row.Bvid)), cancellationToken: ct);
        await Followers.Indexes.CreateOneAsync(new CreateIndexModel<PlatformFollowerSnapshot>(Builders<PlatformFollowerSnapshot>.IndexKeys
            .Ascending(row => row.StreamerId).Descending(row => row.ObservedAtUtc)), cancellationToken: ct);
        await Statistics.Indexes.CreateOneAsync(new CreateIndexModel<PlatformVideoStatisticsSnapshot>(Builders<PlatformVideoStatisticsSnapshot>.IndexKeys
            .Ascending(row => row.StreamerId).Ascending(row => row.Bvid).Descending(row => row.ObservedAtUtc)), cancellationToken: ct);
        await Threads.Indexes.CreateOneAsync(new CreateIndexModel<PlatformCommentThread>(Builders<PlatformCommentThread>.IndexKeys
            .Ascending(row => row.StreamerId).Ascending(row => row.Aid).Ascending(row => row.LastAttemptedAtUtc).Ascending(row => row.CreatedAtUtc).Ascending(row => row.Id)), cancellationToken: ct);
        indexed = true;
    }

    private async Task<Streamer> RequireStreamerAsync(string id, CancellationToken ct) =>
        await Streamers.Find(row => row.Id == id).FirstOrDefaultAsync(ct) ?? throw Missing();

    private Task<bool> SourceEnabledAsync(PlatformCollectionJob job, CancellationToken ct) =>
        long.TryParse(job.StreamerUid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) &&
        uid > 0 ? Streamers.Find(row => row.Id == job.StreamerId && row.Uid == uid && row.DataCollectionEnabled == true).AnyAsync(ct) :
            Task.FromResult(false);

    private async Task<PlatformCollectionSettings> PolicyAsync(CancellationToken ct) => (await settings.GetAsync(ct)).EffectiveDataCollection();

    private Task<FileStream> CommandLockAsync(CancellationToken ct) => PlatformArchiveCleanupService.AcquireCommandLockAsync(context, paths, ct);

    private static string NormalizeKind(string kind) => kind?.Trim().ToUpperInvariant() switch
    {
        "GUARD" or "GUARDS" => "Guards",
        "MEDAL" or "MEDALS" => "Medals",
        "FOLLOWERS" => FOLLOWERS,
        "VIDEOS" or "VIDEODIRECTORY" => VIDEO_DIRECTORY,
        "VIDEOSTATISTICS" => VIDEO_STATISTICS,
        _ => throw Invalid()
    };

    private static bool KindEnabled(PlatformCollectionSettings policy, string kind) => kind switch
    {
        "Medals" => policy.MedalsEnabled,
        "Guards" => policy.GuardsEnabled,
        FOLLOWERS => policy.FollowersEnabled,
        VIDEO_DIRECTORY or VIDEO_STATISTICS => policy.VideosEnabled,
        VIDEO_COMMENTS or VIDEO_REPLIES => policy.VideosEnabled && policy.VideoCommentsEnabled,
        _ => false
    };

    private static TimeSpan Interval(PlatformCollectionSettings policy, string kind) =>
        TimeSpan.FromHours(kind == FOLLOWERS ? policy.FollowerIntervalHours : policy.VideoIntervalHours);

    private static InfrastructureException Invalid(int status = 400) => new(MessageCode.REQUEST_INVALID, status);
    private static InfrastructureException Missing() => new(MessageCode.REQUEST_INVALID, 404);
}
