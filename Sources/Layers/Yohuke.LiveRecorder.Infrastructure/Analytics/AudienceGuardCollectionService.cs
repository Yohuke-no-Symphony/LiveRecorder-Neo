using System.Globalization;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Microsoft.Extensions.Logging;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>按真实直播间采集公开大航海榜单，完整分页后才发布可供分析的历史快照。</summary>
public sealed class AudienceGuardCollectionService(IMongoContext context, ISettingsStore settings, IAppPaths paths, TimeProvider time,
    ILogger<AudienceGuardCollectionService>? logger = null)
{
    private const int MAX_ATTEMPTS = 3;
    private bool indexed;
    private readonly PlatformCollectionCoordinator coordinator = new(context, time);
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private IMongoCollection<AudienceGuardSnapshot> Snapshots => context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
    private IMongoCollection<AudienceGuardMember> Members => context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION);
    private IMongoCollection<AudienceGuardWork> Work => context.Collection<AudienceGuardWork>("audience_guard_work");
    private IMongoCollection<AudienceGuardRoomSchedule> Schedules => context.Collection<AudienceGuardRoomSchedule>("audience_guard_schedule");
    private IMongoCollection<AudienceMedalClock> Clock => context.Collection<AudienceMedalClock>("audience_medal_clock");
    private IMongoCollection<Streamer> Streamers => context.Collection<Streamer>("streamers");
    private static UpdateDefinitionBuilder<AudienceGuardWork> UpdateWork => Builders<AudienceGuardWork>.Update;
    private static UpdateDefinitionBuilder<AudienceGuardSnapshot> UpdateSnapshot => Builders<AudienceGuardSnapshot>.Update;
    private static UpdateDefinitionBuilder<AudienceMedalClock> UpdateClock => Builders<AudienceMedalClock>.Update;

    internal Task<AudienceGuardSnapshot?> ReadStreamerStatusAsync(string streamerId, CancellationToken ct) =>
        Snapshots.Find(row => row.StreamerId == streamerId).SortByDescending(row => row.CreatedAtUtc).FirstOrDefaultAsync(ct)!;

    internal Task<DateTime?> ReadLastCompletedAtAsync(string streamerId, CancellationToken ct) =>
        Snapshots.Find(row => row.StreamerId == streamerId && row.State == "Published")
            .SortByDescending(row => row.FinishedAtUtc).Project(row => row.FinishedAtUtc).FirstOrDefaultAsync(ct);

    internal async Task<(AudienceGuardSnapshot? Job, bool Queued)> QueueStreamerUnderLockAsync(Streamer target,
        DateTime? refreshStartedAt, CancellationToken ct, TaskProvenance? provenance)
    {
        if (target.RoomId <= 0)
        {
            return (null, false);
        }
        await EnsureIndexesAsync(ct);
        var filter = Builders<AudienceGuardSnapshot>.Filter;
        var uid = target.Uid.ToString(CultureInfo.InvariantCulture);
        var pending = filter.Where(row => row.IsActive);
        if (refreshStartedAt is { } since)
        {
            pending |= filter.Where(row => row.StreamerId == target.Id && row.StreamerUid == uid &&
                row.State == "Published" && row.FinishedAtUtc >= since);
        }
        var existing = await Snapshots.Find(filter.Eq(row => row.RoomId, target.RoomId) & pending).FirstOrDefaultAsync(ct);
        if (existing is null)
        {
            return (await StartAsync(target, ct, provenance), true);
        }
        return (existing.StreamerId == target.Id && existing.StreamerUid == uid ? existing : null, false);
    }

    internal async Task<TimeSpan> TickAsync(CancellationToken ct)
    {
        var configuration = await settings.GetAsync(ct);
        var policy = configuration.EffectiveDataCollection();
        if (!policy.GuardsEnabled)
        {
            return TimeSpan.FromSeconds(30);
        }
        await using var guard = await CommandLockAsync(ct);
        await EnsureIndexesAsync(ct);
        var zone = policy.GuardCron is null && policy.GuardRecordingCron is null ? TimeZoneInfo.Utc
            : TimeZoneInfo.FindSystemTimeZoneById(configuration.TimeZone);
        var automatic = Builders<Streamer>.Filter.Ne(row => row.AutomaticCollection.Guards, false);
        using var cursor = await Streamers.Find(automatic & Builders<Streamer>.Filter.Where(row =>
            row.DataCollectionEnabled == true && row.RoomId > 0 && row.Uid > 0)).ToCursorAsync(ct);
        var rooms = new HashSet<long>();
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var target in cursor.Current)
            {
                if (!rooms.Add(target.RoomId))
                {
                    continue;
                }
                await ScheduleAsync(target, policy, zone, ct);
            }
        }
        return TimeSpan.FromSeconds(30);
    }

    /// <summary>向当前可用的分析节点签发受全站请求间隔约束的单页租约。</summary>
    public async Task<GuardRosterAssignment?> ClaimAsync(string workerId, string credentialHash, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        await EnsureIndexesAsync(ct);
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        if (!policy.GuardsEnabled || policy.WorkerId is { } preferred && preferred != workerId)
        {
            return null;
        }
        var clock = await coordinator.ReadAsync(ct);
        if (coordinator.IsBlocked(clock, workerId))
        {
            return null;
        }
        var occupied = clock.ParallelLeases.Where(lease => lease.UntilUtc > Now).Select(lease => lease.StreamerUid).ToArray();
        var pending = await Snapshots.Find(row => row.IsActive && (!occupied.Contains(row.StreamerUid) ||
                row.Provenance == null || row.Provenance.Origin != "Automatic"))
            .SortBy(row => row.CreatedAtUtc).Limit(64).ToListAsync(ct);
        foreach (var snapshot in pending)
        {
            var work = await Work.Find(row => row.Id == snapshot.Id).FirstOrDefaultAsync(ct);
            if (work is null)
            {
                work = new() { Id = snapshot.Id };
                await Work.ReplaceOneAsync(row => row.Id == work.Id, work, new ReplaceOptions { IsUpsert = true }, ct);
            }
            if (work.NextAttemptAtUtc > Now || work.LeaseUntilUtc > Now)
            {
                continue;
            }
            var sourceUid = long.Parse(snapshot.StreamerUid, CultureInfo.InvariantCulture);
            if (!await Streamers.Find(row => row.Id == snapshot.StreamerId && row.DataCollectionEnabled == true &&
                row.RoomId == snapshot.RoomId && row.Uid == sourceUid).AnyAsync(ct))
            {
                await FailAsync(snapshot, "SourceUnavailable", ct);
                continue;
            }
            if (work.Attempts >= MAX_ATTEMPTS)
            {
                await FailAsync(snapshot, "RequestFailed", ct);
                continue;
            }
            var parallel = policy.ParallelCollectionEnabled && snapshot.Provenance?.Origin == "Automatic";
            if (parallel && worker.Capabilities.ParallelPlatformCollectionVersion < PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION ||
                !await coordinator.CanIssueAsync(clock, policy, parallel, workerId, snapshot.StreamerUid, ct))
            {
                continue;
            }
            var token = TranscodeWorkerService.NewSecret();
            var hash = TranscodeWorkerService.SecretHash(token);
            var now = Now;
            var until = now.AddMinutes(2);
            if (parallel)
            {
                await coordinator.ReserveAsync(clock, new(PlatformCollectionCoordinator.GUARDS, snapshot.Id, workerId,
                    credentialHash, hash, snapshot.StreamerUid, now, until), ct);
            }
            await Work.UpdateOneAsync(row => row.Id == snapshot.Id,
                UpdateWork.Set(row => row.WorkerId, workerId).Set(row => row.CredentialHash, credentialHash)
                    .Set(row => row.LeaseTokenHash, hash).Set(row => row.LeaseUntilUtc, until).Inc(row => row.Attempts, 1), cancellationToken: ct);
            var update = UpdateSnapshot.Set(row => row.State, "Running").Set(row => row.CollectionWaitReason, null);
            if (work.NextPage == 1 && snapshot.State == "Queued")
            {
                update = update.Set(row => row.ObservedAtUtc, now).Set(row => row.CollectionStartedAtUtc, now);
            }
            await Snapshots.UpdateOneAsync(row => row.Id == snapshot.Id && row.IsActive, update, cancellationToken: ct);
            if (!parallel)
            {
                await SetClockAsync(UpdateClock.Set(row => row.GuardLeaseUntilUtc, until).Set(row => row.GuardLeaseTokenHash, hash)
                    .Set(row => row.LastRequestAtUtc, now).Max(row => row.CooldownUntilUtc, now.AddSeconds(policy.RequestIntervalSeconds)), ct);
            }
            return new(snapshot.Id, snapshot.RoomId, snapshot.StreamerUid, work.NextPage, token, until, policy.RequestIntervalSeconds, parallel);
        }
        return null;
    }

    /// <summary>幂等接收一页观测，校验完整性并在全量成功时发布不可变批次。</summary>
    public async Task CompleteAsync(string workerId, string credentialHash, string snapshotId, string token,
        GuardRosterPage page, CancellationToken ct)
    {
        Validate(page);
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var clock = await coordinator.ReadAsync(ct);
        var work = await Work.Find(row => row.Id == snapshotId).FirstOrDefaultAsync(ct);
        var hash = token.Length is > 0 and <= 256 ? TranscodeWorkerService.SecretHash(token) : "";
        if (work?.CompletedTokenHash == hash && hash.Length > 0 && work.CompletedWorkerId == workerId &&
            work.CompletedCredentialHash == credentialHash)
        {
            await ReleaseClockAsync(hash, null, ct);
            return;
        }
        var snapshot = await Snapshots.Find(row => row.Id == snapshotId && row.IsActive).FirstOrDefaultAsync(ct);
        if (work is null || snapshot is null || work.WorkerId != workerId || work.CredentialHash != credentialHash ||
            work.LeaseTokenHash != hash || work.LeaseUntilUtc is not { } until || until <= Now || work.NextPage != page.Page)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID, 409);
        }
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        var cooldown = Now.AddSeconds(policy.RequestIntervalSeconds);
        var parallel = PlatformCollectionCoordinator.FindLease(clock, hash);
        var enabled = policy.GuardsEnabled && await Streamers.Find(row => row.Id == snapshot.StreamerId &&
            row.DataCollectionEnabled == true).AnyAsync(ct);
        if (!enabled)
        {
            await FailAsync(snapshot, "SourceUnavailable", ct);
        }
        if (page.Status == "RateLimited")
        {
            await coordinator.RateLimitedAsync(new(PlatformCollectionCoordinator.GUARDS, snapshotId, workerId,
                credentialHash, hash, Now, parallel is not null), policy, page.RetryAfterSeconds, ct);
            return;
        }
        if (enabled && page.Status != "Complete")
        {
            if (work.Attempts >= MAX_ATTEMPTS || page.Error == "InvalidResponse")
            {
                await FailAsync(snapshot, page.Error ?? page.Status, ct);
            }
            else
            {
                await Work.UpdateOneAsync(row => row.Id == snapshotId,
                    UpdateWork.Set(row => row.NextAttemptAtUtc, Now.AddSeconds(30 * work.Attempts)),
                    cancellationToken: ct);
                await Snapshots.UpdateOneAsync(row => row.Id == snapshotId && row.IsActive,
                    UpdateSnapshot.Set(row => row.CollectionWaitReason, page.Error ?? page.Status), cancellationToken: ct);
            }
        }
        else if (enabled)
        {
            await AcceptPageAsync(snapshot, work, page, ct);
            await coordinator.ResetAfterSuccessAsync(parallel?.IssuedAtUtc ?? clock.LastRequestAtUtc ?? Now, ct);
        }
        await Work.UpdateOneAsync(row => row.Id == snapshotId, UpdateWork.Set(row => row.LeaseUntilUtc, null)
            .Set(row => row.LeaseTokenHash, null).Set(row => row.CompletedTokenHash, hash)
            .Set(row => row.CompletedWorkerId, workerId).Set(row => row.CompletedCredentialHash, credentialHash), cancellationToken: ct);
        await ReleaseClockAsync(hash, cooldown, ct);
    }

    private async Task ReleaseClockAsync(string hash, DateTime? cooldown, CancellationToken ct)
    {
        var release = UpdateClock.Set(row => row.GuardLeaseUntilUtc, null).Set(row => row.GuardLeaseTokenHash, null);
        if (cooldown is { } until)
        {
            release = release.Max(row => row.CooldownUntilUtc, until);
        }
        await Clock.UpdateOneAsync(row => row.Id == "global" && row.GuardLeaseTokenHash == hash, release, cancellationToken: ct);
        await coordinator.ReleaseParallelAsync(hash, ct);
    }

    private async Task ScheduleAsync(Streamer target, PlatformCollectionSettings policy, TimeZoneInfo zone, CancellationToken ct)
    {
        var key = target.RoomId.ToString(CultureInfo.InvariantCulture);
        var schedule = await Schedules.Find(row => row.Id == key).FirstOrDefaultAsync(ct) ?? new() { Id = key };
        var recording = UsesRecordingSchedule(target, policy);
        var session = recording ? await context.Collection<BroadcastSession>("sessions")
            .Find(row => row.StreamerId == target.Id && !row.IsTrashed && !row.IsHidden && row.EndedAtUtc == null)
            .SortByDescending(row => row.StartedAtUtc).Project(row => row.Id).FirstOrDefaultAsync(ct) : null;
        var started = recording && (!schedule.WasRecording || session is not null && schedule.RecordingSessionId != session);
        schedule.WasRecording = recording;
        schedule.RecordingSessionId = session;
        var cron = recording ? policy.GuardRecordingCron : policy.GuardCron;
        if (cron is not null)
        {
            schedule.PendingRecordingStart = false;
            await ScheduleCronAsync(target, schedule, cron, zone, ct);
        }
        else
        {
            await ScheduleIntervalAsync(target, policy, schedule, recording, started, ct);
        }
        await Schedules.ReplaceOneAsync(row => row.Id == key, schedule, new ReplaceOptions { IsUpsert = true }, ct);
    }

    private async Task ScheduleIntervalAsync(Streamer target, PlatformCollectionSettings policy, AudienceGuardRoomSchedule schedule,
        bool recording, bool started, CancellationToken ct)
    {
        schedule.PendingRecordingStart |= started;
        var interval = recording ? TimeSpan.FromMinutes(policy.GuardRecordingIntervalMinutes) : TimeSpan.FromHours(policy.GuardIntervalHours);
        var due = schedule.LastSuccessAtUtc is null || schedule.LastSuccessAtUtc <= Now - interval || schedule.PendingRecordingStart;
        var recentSuccess = schedule.LastSuccessAtUtc > Now.AddMinutes(-15);
        var recentAttempt = schedule.LastAttemptAtUtc > Now.AddMinutes(-5);
        var active = due && await Snapshots.Find(row => row.RoomId == target.RoomId && row.IsActive).AnyAsync(ct);
        if (recentSuccess || active)
        {
            schedule.PendingRecordingStart = false;
        }
        if (due && !recentSuccess && !recentAttempt && !active)
        {
            try
            {
                await StartAsync(target, ct, TaskProvenance.Automatic());
                schedule.LastAttemptAtUtc = Now;
                schedule.PendingRecordingStart = false;
            }
            catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
            }
        }
    }

    private async Task ScheduleCronAsync(Streamer target, AudienceGuardRoomSchedule schedule, string cron, TimeZoneInfo zone,
        CancellationToken ct)
    {
        var now = Now;
        var minute = PlatformCollectionCron.GetCurrentOccurrenceUtc(cron, now, zone);
        if (minute is not { } occurrence || schedule.LastCronOccurrenceAtUtc >= occurrence)
        {
            return;
        }
        var occupied = await Snapshots.Find(row => row.RoomId == target.RoomId && (row.IsActive || row.FinishedAtUtc >= occurrence)).AnyAsync(ct);
        if (!occupied)
        {
            var id = FormattableString.Invariant($"guard-cron-{target.RoomId}-{occurrence.Ticks}");
            try
            {
                await StartAsync(target, ct, TaskProvenance.Automatic(), id);
                schedule.LastAttemptAtUtc = now;
            }
            catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
            }
        }
        schedule.LastCronOccurrenceAtUtc = occurrence;
    }

    internal static bool UsesRecordingSchedule(Streamer target, PlatformCollectionSettings policy) =>
        policy.GuardCollectDuringRecording && target.State == "Recording";

    private async Task<AudienceGuardSnapshot> StartAsync(Streamer target, CancellationToken ct, TaskProvenance? provenance, string? id = null)
    {
        var snapshot = new AudienceGuardSnapshot
        {
            Id = id ?? Guid.NewGuid().ToString("N"), Provenance = provenance,
            StreamerId = target.Id, RoomId = target.RoomId, StreamerUid = target.Uid.ToString(CultureInfo.InvariantCulture),
            CreatedAtUtc = Now, ObservedAtUtc = Now
        };
        await Snapshots.InsertOneAsync(snapshot, cancellationToken: ct);
        return snapshot;
    }

    private async Task AcceptPageAsync(AudienceGuardSnapshot snapshot, AudienceGuardWork work, GuardRosterPage page, CancellationToken ct)
    {
        if (work.TotalPages is { } previous && previous != page.TotalPages ||
            snapshot.ExpectedCount is { } expected && expected != page.TotalCount)
        {
            await FailAsync(snapshot, "RosterChanged", ct);
            return;
        }
        if (page.Members.Length > 0)
        {
            var writes = page.Members.Select(member =>
            {
                var update = Builders<AudienceGuardMember>.Update.SetOnInsert(row => row.Id, snapshot.Id + ":" + member.Uid)
                    .SetOnInsert(row => row.SnapshotId, snapshot.Id).SetOnInsert(row => row.Uid, member.Uid)
                    .SetOnInsert(row => row.GuardLevel, member.GuardLevel)
                    .SetOnInsert(row => row.AccompanyDays, member.AccompanyDays).SetOnInsert(row => row.Rank, member.Rank)
                    .SetOnInsert(row => row.CreatedAtUtc, Now);
                if (!string.IsNullOrWhiteSpace(member.UserName))
                {
                    update = update.Set(row => row.UserName, member.UserName);
                }
                if (member.AvatarUrl is not null)
                {
                    update = update.Set(row => row.AvatarUrl, member.AvatarUrl);
                }
                return new UpdateOneModel<AudienceGuardMember>(
                    Builders<AudienceGuardMember>.Filter.Where(row => row.SnapshotId == snapshot.Id && row.Uid == member.Uid),
                    update) { IsUpsert = true };
            });
            await Members.BulkWriteAsync(writes, cancellationToken: ct);
        }
        var count = await Members.CountDocumentsAsync(row => row.SnapshotId == snapshot.Id, cancellationToken: ct);
        if (count > page.TotalCount)
        {
            await FailAsync(snapshot, "IncompleteRoster", ct);
            return;
        }
        var lastPage = page.Page == page.TotalPages;
        if (lastPage && count != page.TotalCount)
        {
            await FailAsync(snapshot, "IncompleteRoster", ct);
            return;
        }
        await Snapshots.UpdateOneAsync(row => row.Id == snapshot.Id && row.IsActive,
            UpdateSnapshot.Set(row => row.ExpectedCount, page.TotalCount).Set(row => row.MemberCount, (int)count)
                .Set(row => row.CompletedPages, page.Page).Set(row => row.TotalPages, page.TotalPages)
                .Set(row => row.CollectionWaitReason, null), cancellationToken: ct);
        if (lastPage)
        {
            if (snapshot.PublishingStartedAtUtc is null)
            {
                await Snapshots.UpdateOneAsync(row => row.Id == snapshot.Id && row.IsActive,
                    UpdateSnapshot.Set(row => row.PublishingStartedAtUtc, Now), cancellationToken: ct);
            }
            var completed = Now;
            await Snapshots.UpdateOneAsync(row => row.Id == snapshot.Id && row.IsActive,
                UpdateSnapshot.Set(row => row.State, "Published").Set(row => row.IsActive, false)
                    .Set(row => row.FinishedAtUtc, completed).Set(row => row.PublishedAtUtc, completed), cancellationToken: ct);
            await Schedules.UpdateOneAsync(row => row.Id == snapshot.RoomId.ToString(CultureInfo.InvariantCulture),
                Builders<AudienceGuardRoomSchedule>.Update.Set(row => row.LastSuccessAtUtc, completed), cancellationToken: ct);
            return;
        }
        await Work.UpdateOneAsync(row => row.Id == snapshot.Id, UpdateWork.Set(row => row.TotalPages, page.TotalPages)
            .Set(row => row.NextPage, page.Page + 1).Set(row => row.Attempts, 0).Set(row => row.NextAttemptAtUtc, Now), cancellationToken: ct);
    }

    private async Task FailAsync(AudienceGuardSnapshot snapshot, string error, CancellationToken ct)
    {
        logger?.LogWarning("Guard roster collection failed ({ErrorCode}) for snapshot {SnapshotId}", error, snapshot.Id);
        await Snapshots.UpdateOneAsync(row => row.Id == snapshot.Id && row.IsActive,
            UpdateSnapshot.Set(row => row.State, "Failed").Set(row => row.IsActive, false)
                .Set(row => row.FinishedAtUtc, Now).Set(row => row.Error, error), cancellationToken: ct);
        await Schedules.UpdateOneAsync(row => row.Id == snapshot.RoomId.ToString(CultureInfo.InvariantCulture),
            Builders<AudienceGuardRoomSchedule>.Update.Set(row => row.LastAttemptAtUtc, Now), cancellationToken: ct);
    }

    private async Task EnsureIndexesAsync(CancellationToken ct)
    {
        if (indexed)
        {
            return;
        }
        await Snapshots.Indexes.CreateManyAsync([
            new(Builders<AudienceGuardSnapshot>.IndexKeys.Ascending(row => row.RoomId),
                new CreateIndexOptions<AudienceGuardSnapshot> { Name = "active_room", Unique = true,
                    PartialFilterExpression = Builders<AudienceGuardSnapshot>.Filter.Eq(row => row.IsActive, true) }),
            new(Builders<AudienceGuardSnapshot>.IndexKeys.Ascending(row => row.RoomId).Descending(row => row.PublishedAtUtc)),
            new(Builders<AudienceGuardSnapshot>.IndexKeys.Ascending(row => row.RoomId).Ascending(row => row.StreamerUid)
                .Ascending(row => row.State).Descending(row => row.FinishedAtUtc)),
            new(Builders<AudienceGuardSnapshot>.IndexKeys.Ascending(row => row.State).Ascending(row => row.CreatedAtUtc))
        ], ct);
        await Members.Indexes.CreateOneAsync(new CreateIndexModel<AudienceGuardMember>(
            Builders<AudienceGuardMember>.IndexKeys.Ascending(row => row.SnapshotId).Ascending(row => row.Uid),
            new CreateIndexOptions { Unique = true }), cancellationToken: ct);
        indexed = true;
    }

    private async Task<TranscodeWorker> RequireWorkerAsync(string id, string credentialHash, CancellationToken ct)
    {
        var worker = await context.Collection<TranscodeWorker>("transcodeWorkers")
            .Find(row => row.Id == id && row.Enabled && row.Kind == "Analytics").FirstOrDefaultAsync(ct);
        if (worker is null || string.IsNullOrEmpty(credentialHash) || worker.Capabilities.GuardRosterExecutionVersion < GuardRosterAssignment.EXECUTION_VERSION)
        {
            throw new InfrastructureException(MessageCode.REQUEST_UNAUTHORIZED, 401);
        }
        TranscodeWorkerService.RequireCredential(worker, credentialHash);
        return worker;
    }

    private Task<FileStream> CommandLockAsync(CancellationToken ct) => PlatformArchiveCleanupService.AcquireCommandLockAsync(context, paths, ct);

    private Task SetClockAsync(UpdateDefinition<AudienceMedalClock> update, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global", update, new UpdateOptions { IsUpsert = true }, ct);

    private static void Validate(GuardRosterPage page)
    {
        if (page is null || page.Page is < 1 or > GuardRosterAssignment.MAX_PAGES || page.Members is null ||
            page.Members.Length > GuardRosterPage.MAX_MEMBERS || page.Status is not ("Complete" or "Failed" or "RateLimited") ||
            page.RetryAfterSeconds is < 0 || page.Error is not (null or "HttpError" or "InvalidResponse" or "RequestFailed") ||
            page.Status == "Complete" && (page.TotalPages is null or < 1 or > GuardRosterAssignment.MAX_PAGES ||
                page.TotalCount is null or < 0 or > GuardRosterAssignment.MAX_PAGES * GuardRosterAssignment.PAGE_SIZE + 3 || page.Page > page.TotalPages) ||
            page.Status != "Complete" && page.Members.Length != 0 ||
            page.Members.Any(row => row is null || !long.TryParse(row.Uid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ||
                uid <= 0 || uid.ToString(CultureInfo.InvariantCulture) != row.Uid || row.UserName is null ||
                row.UserName.Length > GuardRosterPage.MAX_NAME_LENGTH || PlatformImageUrl.Normalize(row.AvatarUrl) != row.AvatarUrl ||
                row.GuardLevel is < 1 or > 3 || row.AccompanyDays < 0 || row.Rank < 0))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
    }
}
