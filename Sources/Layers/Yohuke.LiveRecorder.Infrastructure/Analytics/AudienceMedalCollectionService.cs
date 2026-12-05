using System.Globalization;
using System.Runtime.CompilerServices;
using Yohuke.LiveRecorder.Analytics.Contracts;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Bilibili;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>管理公开粉丝牌墙的请求范围、恢复进度和全站访问间隔。</summary>
public sealed partial class AudienceMedalCollectionService
{
    private static readonly string[] Active = ["Preparing", "Queued", "Running", "Paused"];
    private readonly IMongoContext context;
    private readonly ISettingsStore settings;
    private readonly AudienceMedalStore store;
    private readonly AudienceMedalEligibility eligibility;
    private readonly AgentIdentityIndexer identities;
    private readonly BilibiliService bilibili;
    private readonly OperationsAnalyticsReportService reports;
    private readonly IAppPaths paths;
    private readonly TimeProvider time;
    private readonly WorkerConnectionStatusTracker connections;
    private readonly PlatformCollectionCoordinator coordinator;
    private bool indexed;

    internal AudienceMedalCollectionService(IMongoContext context, ISettingsStore settings, AudienceMedalStore store,
        AudienceMedalEligibility eligibility, BilibiliService bilibili, OperationsAnalyticsReportService reports, IAppPaths paths,
        TimeProvider time, WorkerConnectionStatusTracker connections, AgentIdentityIndexer identities)
    {
        this.context = context;
        this.settings = settings;
        this.store = store;
        this.eligibility = eligibility;
        this.identities = identities;
        this.bilibili = bilibili;
        this.reports = reports;
        this.paths = paths;
        this.time = time;
        this.connections = connections;
        coordinator = new(context, time);
    }

    private IMongoCollection<AudienceMedalJob> Jobs => context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
    private IMongoCollection<AudienceMedalWorkItem> Items => context.Collection<AudienceMedalWorkItem>("audience_medal_work");
    private IMongoCollection<AudienceMedalClock> Clock => context.Collection<AudienceMedalClock>("audience_medal_clock");
    private static UpdateDefinitionBuilder<AudienceMedalJob> Set => Builders<AudienceMedalJob>.Update;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private static bool SamplesEveryUser(AudienceMedalJob job) => job.Kind is "All" or "Session";

    /// <summary>读取管理员可见的最近采集任务。</summary>
    public async Task<AudienceMedalManagementStatus> StatusAsync(CancellationToken ct)
    {
        var jobs = await Jobs.Find(FilterDefinition<AudienceMedalJob>.Empty)
            .SortByDescending(job => job.CreatedAtUtc).Limit(50).ToListAsync(ct);
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
        return new(jobs, clock?.CooldownUntilUtc);
    }

    /// <summary>返回指定用户发起的当前报告最近一次补采。</summary>
    public async Task<AudienceMedalJob?> StatusForReportAsync(string reportId, string ownerId, CancellationToken ct)
    {
        var job = await Jobs.Find(row => row.Kind == "Report" && row.OwnerId == ownerId && row.ReportId == reportId)
            .SortByDescending(row => row.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (job is not null)
        {
            await RefreshWaitingAsync([job], ct);
        }
        return job;
    }

    /// <summary>为全站已知观众建立一次强制刷新任务。</summary>
    public async Task<AudienceMedalJob> QueueAllAsync(string? accountId, CancellationToken ct, string? workerId = null, string? ownerId = null)
    {
        await using var guard = await CommandLockAsync(ct);
        var existing = await Jobs.Find(job => job.Kind == "All" && Active.Contains(job.State)).FirstOrDefaultAsync(ct);
        return existing ?? await CreateAsync("All", null, ownerId, accountId, ct, workerId);
    }

    /// <summary>仅为报告拥有者的固定观众范围安排过期及首次采集。</summary>
    public async Task<AudienceMedalJob> QueueReportAsync(string reportId, string ownerId, IEnumerable<string> uids,
        string? accountId, CancellationToken ct)
    {
        AudienceMedalJob job;
        await using (var guard = await CommandLockAsync(ct))
        {
            var existing = await Jobs.Find(row => row.Kind == "Report" && row.ReportId == reportId && row.OwnerId == ownerId
                && Active.Contains(row.State)).FirstOrDefaultAsync(ct);
            if (existing is not null)
            {
                return existing;
            }
            job = await CreateAsync("Report", reportId, ownerId, accountId, ct);
        }
        await RecoverPreparationAsync(job, ct, uids);
        return await RequireAsync(job.Id, ct);
    }

    /// <summary>继续暂停的任务，允许管理员更换实际采集账号。</summary>
    public async Task<AudienceMedalJob> ResumeAsync(string id, string? accountId, CancellationToken ct)
    {
        await using var guard = await CommandLockAsync(ct);
        var job = await RequireAsync(id, ct);
        if (job.State != "Paused")
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID, 409);
        }
        await ValidateAccountAsync(accountId ?? job.AccountId, ct);
        var bound = await SelectAccountAsync(accountId ?? job.AccountId, ct);
        await Jobs.UpdateOneAsync(row => row.Id == id && row.State == "Paused",
            Set.Set(row => row.AccountId, bound).Set(row => row.PreferredAccountId, accountId ?? job.PreferredAccountId)
                .Set(row => row.State, "Queued").Set(row => row.Error, null), cancellationToken: ct);
        return await RequireAsync(id, ct);
    }

    /// <summary>终止未完成的采集；已取得的观测继续保留。</summary>
    public async Task<AudienceMedalJob> CancelAsync(string id, CancellationToken ct)
    {
        await using var guard = await CommandLockAsync(ct);
        await Jobs.UpdateOneAsync(row => row.Id == id && Active.Contains(row.State),
            Set.Set(row => row.State, "Cancelled").Set(row => row.FinishedAtUtc, Now), cancellationToken: ct);
        var clock = await coordinator.ReadAsync(ct);
        if (clock.JobId == id && clock.AccountVersion is null && clock.LeaseUntilUtc is not null)
        {
            await ReleaseLeaseAsync(clock, false, ct);
        }
        foreach (var parallel in clock.ParallelLeases.Where(lease =>
                     lease.Kind == PlatformCollectionCoordinator.MEDALS && lease.JobId == id && lease.AccountVersion is null))
        {
            await coordinator.ReleaseParallelAsync(parallel.TokenHash, ct);
        }
        return await RequireAsync(id, ct);
    }

    /// <summary>校验管理员明确选择的采集账号仍然可用。</summary>
    public async Task ValidateAccountAsync(string? accountId, CancellationToken ct)
    {
        if (accountId is not null && !await bilibili.IsMedalAccountValidAsync(accountId, ct))
        {
            throw new InfrastructureException(MessageCode.BILIBILI_ACCOUNT_UNAVAILABLE, 409);
        }
    }

    /// <summary>确认指定的后台节点是已登记的分析节点，离线节点允许预选。</summary>
    public async Task ValidateWorkerAsync(string? workerId, CancellationToken ct)
    {
        if (workerId is not null && !await Workers.Find(row => row.Id == workerId && row.Kind == "Analytics" && row.Enabled
            && row.Capabilities.AudienceMedalExecutionVersion >= AudienceMedalAssignment.MIN_EXECUTION_VERSION).AnyAsync(ct))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
    }

    private Task<FileStream> CommandLockAsync(CancellationToken ct) =>
        PlatformArchiveCleanupService.AcquireCommandLockAsync(context, paths, ct);

    private async Task<AudienceMedalJob> RequireAsync(string id, CancellationToken ct) =>
        await Jobs.Find(job => job.Id == id).FirstOrDefaultAsync(ct)
            ?? throw new InfrastructureException(MessageCode.REQUEST_INVALID, 404);

    private async Task<string?> SelectAccountAsync(string? accountId, CancellationToken ct)
    {
        var configured = (await settings.GetAsync(ct)).EffectiveDataCollection().AccountId;
        return await bilibili.SelectMedalAccountAsync(accountId ?? configured, ct);
    }

    private async Task<AudienceMedalJob> CreateAsync(string kind, string? reportId, string? ownerId, string? accountId, CancellationToken ct,
        string? workerId = null, BroadcastSession? session = null, bool refreshSession = false, PlatformCollectionSettings? policy = null)
    {
        await ValidateWorkerAsync(workerId, ct);
        await ValidateAccountAsync(accountId, ct);
        policy ??= (await settings.GetAsync(ct)).EffectiveDataCollection();
        var job = new AudienceMedalJob
        {
            Kind = kind, ReportId = reportId, OwnerId = ownerId, CreatedAtUtc = Now,
            WorkerId = workerId ?? policy.WorkerId,
            AutomaticStreamerId = refreshSession ? null : session?.StreamerId, PreferredAccountId = accountId,
            AccountId = await bilibili.SelectMedalAccountAsync(accountId ?? policy.AccountId, ct)
        };
        if (session is not null)
        {
            if (!refreshSession)
            {
                job.Id = SessionJobId(session.Id);
            }
            job.SessionId = session.Id;
            job.SessionTitle = session.Title;
        }
        await Jobs.InsertOneAsync(job, cancellationToken: ct);
        return job;
    }

    internal async Task<TimeSpan> TickAsync(CancellationToken ct)
    {
        await using var guard = await MediaJobExecutionLock.AcquireAsync(paths, "audience-medal-collector", ct);
        if (!indexed)
        {
            await store.EnsureIndexesAsync(ct);
            await Items.Indexes.CreateOneAsync(new CreateIndexModel<AudienceMedalWorkItem>(Builders<AudienceMedalWorkItem>.IndexKeys
                .Ascending(row => row.JobId).Ascending(row => row.State).Ascending(row => row.Uid)), cancellationToken: ct);
            var jobKeys = Builders<AudienceMedalJob>.IndexKeys;
            await Jobs.Indexes.CreateManyAsync([
                new(jobKeys.Ascending(row => row.State).Ascending(row => row.CreatedAtUtc)),
                new(jobKeys.Ascending(row => row.Kind).Descending(row => row.CreatedAtUtc).Descending(row => row.Id))
            ], ct);
            await Sessions.Indexes.CreateOneAsync(new CreateIndexModel<BroadcastSession>(
                Builders<BroadcastSession>.IndexKeys.Ascending(row => row.PendingMedalCollectionAtUtc),
                new CreateIndexOptions<BroadcastSession> { PartialFilterExpression = PendingSessions }), cancellationToken: ct);
            indexed = true;
        }
        await RetireScheduledJobsAsync(ct);
        await QueuePendingSessionsAsync(ct);
        using var preparing = await Jobs.Find(row => row.State == "Preparing" && row.Kind != "Scheduled")
            .SortBy(row => row.CreatedAtUtc).ToCursorAsync(ct);
        while (await preparing.MoveNextAsync(ct))
        {
            foreach (var job in preparing.Current)
            {
                await RecoverPreparationAsync(job, ct);
            }
        }
        await RecoverAccountsAsync(ct);
        return TimeSpan.FromSeconds(3);
    }

    private async Task RecoverPreparationAsync(AudienceMedalJob job, CancellationToken ct, IEnumerable<string>? captured = null)
    {
        await using var guard = await MediaJobExecutionLock.AcquireAsync(paths, "audience-medal-prepare-" + job.Id, ct);
        var filters = Builders<AudienceMedalJob>.Filter;
        var preparing = filters.Where(row => row.Id == job.Id && row.State == "Preparing");
        var started = await Jobs.UpdateOneAsync(preparing & filters.Type(nameof(AudienceMedalJob.PreparationStartedAtUtc), BsonType.Null),
            Set.Set(row => row.PreparationStartedAtUtc, Now), cancellationToken: ct);
        if (started.MatchedCount == 0 && !await Jobs.Find(preparing).AnyAsync(ct))
        {
            return;
        }
        try
        {
            if (job.Kind == "Session")
            {
                await PrepareSessionAsync(job, ct);
                return;
            }
            var users = job.Kind == "Report"
                ? YieldAsync(captured ?? await reports.ReadMedalAudienceAsync(job.ReportId!, job.OwnerId!, ct, allowStaleSnapshot: true), ct)
                : eligibility.EnumerateAsync(job.CreatedAtUtc, ct, requireCollection: true);
            await PrepareAsync(job, users, ct);
        }
        catch (Exception error) when (error is InfrastructureException or InvalidDataException or FileNotFoundException)
        {
            await Jobs.UpdateOneAsync(row => row.Id == job.Id && row.State == "Preparing",
                Set.Set(row => row.State, "Failed").Set(row => row.Error, "CollectionFailed").Set(row => row.FinishedAtUtc, Now), cancellationToken: ct);
        }
    }

    private async Task RecoverAccountsAsync(CancellationToken ct)
    {
        using var pending = await Jobs.Find(row => row.State == "Paused" && row.Error == "AccountUnavailable").ToCursorAsync(ct);
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        AudienceMedalClock? clock = null;
        while (await pending.MoveNextAsync(ct))
        {
            foreach (var job in pending.Current)
            {
                string? accountId;
                if (policy.ParallelCollectionEnabled && job.AutomaticStreamerId is not null)
                {
                    clock ??= await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct) ?? new();
                    accountId = (await coordinator.SelectAccountAsync(bilibili, policy, clock, job.PreferredAccountId, true, ct)).Id;
                }
                else
                {
                    accountId = job.AccountId ?? await SelectAccountAsync(null, ct);
                }
                if (accountId is not null && await bilibili.IsMedalAccountValidAsync(accountId, ct))
                {
                    await Jobs.UpdateOneAsync(row => row.Id == job.Id && row.State == "Paused" && row.AccountId == job.AccountId,
                        Set.Set(row => row.State, "Queued").Set(row => row.AccountId, accountId).Set(row => row.Error, null),
                        cancellationToken: ct);
                }
            }
        }
    }

    private Task PauseAsync(AudienceMedalJob job, CancellationToken ct) =>
        Jobs.UpdateOneAsync(row => row.Id == job.Id && (row.State == "Running" || row.State == "Queued"),
            Set.Set(row => row.State, "Paused").Set(row => row.Error, "AccountUnavailable"), cancellationToken: ct);

    private Task SetClockAsync(UpdateDefinition<AudienceMedalClock> update, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global", update, new UpdateOptions { IsUpsert = true }, ct);

    private async Task FinishItemAsync(AudienceMedalJob job, AudienceMedalWorkItem item, string status, CancellationToken ct, string? error = null)
    {
        var update = Set.Inc(row => row.Processed, 1).Set(row => row.LastProcessedItemId, item.Id);
        update = StartCollection(job, update);
        update = status switch
        {
            "Hidden" => update.Inc(job => job.Hidden, 1),
            "Failed" => update.Inc(job => job.Failed, 1)
                .Inc(job => job.FailureReasons[error ?? "RequestFailed"], 1),
            "Complete" or "Partial" or "WornOnly" => update.Inc(job => job.Succeeded, 1),
            _ => update
        };
        await Jobs.UpdateOneAsync(job => job.Id == item.JobId && (job.State == "Queued" || job.State == "Running")
            && job.LastProcessedItemId != item.Id, update, cancellationToken: ct);
        await Items.UpdateOneAsync(row => row.Id == item.Id && row.State == "Pending",
            Builders<AudienceMedalWorkItem>.Update.Set(row => row.State, status), cancellationToken: ct);
        await Jobs.UpdateOneAsync(job => job.Id == item.JobId && (job.State == "Queued" || job.State == "Running")
            && job.Processed == job.Total, Set.Set(job => job.State, "Completed").Set(job => job.FinishedAtUtc, Now),
            cancellationToken: ct);
    }

    private UpdateDefinition<AudienceMedalJob> StartCollection(AudienceMedalJob job, UpdateDefinition<AudienceMedalJob> update)
    {
        return job.CollectionStartedAtUtc is null && job.ExecutingWorkerId is null && job.Processed == 0
            ? update.Set(row => row.CollectionStartedAtUtc, Now) : update;
    }

    private async Task PrepareAsync(AudienceMedalJob job, IAsyncEnumerable<string> users, CancellationToken ct)
    {
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection().ToLegacyMedals();
        var batch = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var uid in users.WithCancellation(ct))
        {
            if (!long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0
                || value.ToString(CultureInfo.InvariantCulture) != uid)
            {
                continue;
            }
            batch.Add(uid);
            if (batch.Count == 256)
            {
                if (!await Jobs.Find(row => row.Id == job.Id && row.State == "Preparing").AnyAsync(ct))
                {
                    return;
                }
                await WriteBatchAsync();
            }
        }
        await WriteBatchAsync();
        var total = checked((int)await Items.CountDocumentsAsync(row => row.JobId == job.Id, cancellationToken: ct));
        var prepared = Now;
        await Jobs.UpdateOneAsync(row => row.Id == job.Id && row.State == "Preparing",
            Set.Set(row => row.State, total == 0 ? "Completed" : "Queued").Set(row => row.Total, total)
                .Set(row => row.PreparedAtUtc, prepared).Set(row => row.FinishedAtUtc, total == 0 ? prepared : null), cancellationToken: ct);

        async Task WriteBatchAsync()
        {
            if (batch.Count == 0)
            {
                return;
            }
            IEnumerable<string> due = SamplesEveryUser(job) ? batch : await DueAsync(batch, policy, job.CreatedAtUtc, ct);
            var writes = due.Select(uid =>
            {
                var id = job.Id + ":" + uid;
                var patch = Builders<AudienceMedalWorkItem>.Update.SetOnInsert(item => item.JobId, job.Id)
                    .SetOnInsert(item => item.Uid, uid).SetOnInsert(item => item.State, "Pending");
                return new UpdateOneModel<AudienceMedalWorkItem>(Builders<AudienceMedalWorkItem>.Filter.Eq(item => item.Id, id), patch)
                    { IsUpsert = true };
            }).ToList();
            if (writes.Count > 0)
            {
                await Items.BulkWriteAsync(writes, new BulkWriteOptions { IsOrdered = false }, ct);
            }
            batch.Clear();
        }
    }

    private async Task<HashSet<string>> DueAsync(IReadOnlyCollection<string> users, AudienceMedalSettings policy, DateTime cutoff,
        CancellationToken ct)
    {
        var latest = await store.LatestAsync(users, cutoff, ct);
        return users.Where(uid => !latest.TryGetValue(uid, out var row) || row.Status == "Failed" ||
            row.ObservedAtUtc <= cutoff.AddDays(-policy.RefreshAfterDays)).ToHashSet(StringComparer.Ordinal);
    }

    private static async IAsyncEnumerable<string> YieldAsync(IEnumerable<string> users, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        foreach (var uid in users)
        {
            ct.ThrowIfCancellationRequested();
            yield return uid;
        }
    }
}
