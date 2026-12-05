using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class AudienceMedalCollectionService
{
    /// <summary>按 ID 读取管理详情，未指定 ID 时优先读取活跃的全量任务，其次取最近的全量任务。</summary>
    public async Task<(AudienceMedalJob? Job, DateTime? CooldownUntilUtc)> ReadJobAsync(string? id, CancellationToken ct)
    {
        AudienceMedalJob? job;
        if (id is not null)
        {
            job = await RequireAsync(id, ct);
        }
        else
        {
            var full = Builders<AudienceMedalJob>.Filter.Eq(row => row.Kind, "All");
            var newest = Builders<AudienceMedalJob>.Sort.Descending(row => row.CreatedAtUtc).Descending(row => row.Id);
            job = await Jobs.Find(full & Builders<AudienceMedalJob>.Filter.In(row => row.State, Active)).Sort(newest).FirstOrDefaultAsync(ct)
                ?? await Jobs.Find(full).Sort(newest).FirstOrDefaultAsync(ct);
        }
        var cooldown = job is null ? null : await RefreshWaitingAsync([job], ct);
        return (job, cooldown);
    }

    /// <summary>根据节点租约、全站请求间隔和平台退避更新任务的等待原因，返回受影响任务的下一次可采集时间。</summary>
    public async Task<DateTime?> RefreshWaitingAsync(IReadOnlyList<AudienceMedalJob> jobs, CancellationToken ct)
    {
        var dispatchable = jobs.Where(job => job.State is "Queued" or "Running").ToArray();
        if (dispatchable.Length == 0)
        {
            return null;
        }

        var now = Now;
        var clock = await Clock.Find(row => row.Id == "global").Project(row => new
        {
            row.JobId, row.WorkerId, row.LeaseUntilUtc, row.CooldownUntilUtc, row.RateLimitedUntilUtc,
            row.LastRequestAtUtc, row.RateLimitedAttempts, row.ParallelLeases
        }).FirstOrDefaultAsync(ct);
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        var intervalEnd = clock?.LastRequestAtUtc?.AddSeconds(policy.RequestIntervalSeconds) ?? DateTime.MinValue;
        var cooldown = clock?.CooldownUntilUtc ?? DateTime.MinValue;
        var serialRequest = intervalEnd > cooldown ? intervalEnd : cooldown;
        var rateLimited = clock?.RateLimitedUntilUtc > now ||
            clock?.RateLimitedUntilUtc is null && clock?.RateLimitedAttempts > 0 && cooldown > intervalEnd;
        var capable = await Workers.Find(node => node.Enabled && node.Kind == "Analytics"
            && node.Capabilities.AudienceMedalExecutionVersion >= AudienceMedalAssignment.MIN_EXECUTION_VERSION)
            .Project(node => new { node.Id, node.Capabilities.ParallelPlatformCollectionVersion }).ToListAsync(ct);
        var activeParallel = clock?.ParallelLeases?.Where(lease => lease.Kind == PlatformCollectionCoordinator.MEDALS &&
            lease.UntilUtc > now).ToArray() ?? [];
        var online = capable.Where(worker => connections.IsOnline(worker.Id) ||
            clock?.LeaseUntilUtc > now && clock.WorkerId == worker.Id || activeParallel.Any(lease => lease.WorkerId == worker.Id)).ToArray();

        DateTime? hasRequestDelayUntil = null;
        foreach (var job in dispatchable)
        {
            var parallel = policy.ParallelCollectionEnabled && (job.AutomaticStreamerId is not null ||
                job.SessionId is { } sessionId && job.Id == SessionJobId(sessionId));
            var available = online.Any(worker => (job.WorkerId is null || job.WorkerId == worker.Id) &&
                (!parallel || worker.ParallelPlatformCollectionVersion >= PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION));
            var nextRequest = parallel ? cooldown : serialRequest;
            var hasLease = clock?.JobId == job.Id && clock.LeaseUntilUtc > now ||
                activeParallel.Any(lease => lease.JobId == job.Id);
            if (hasLease)
            {
                job.CollectionWaitReason = null;
            }
            else if (nextRequest > now)
            {
                if (hasRequestDelayUntil is null || nextRequest > hasRequestDelayUntil)
                {
                    hasRequestDelayUntil = nextRequest;
                }
                var started = job.CollectionStartedAtUtc.HasValue || job.Processed > 0;
                job.CollectionWaitReason = started ? null : rateLimited ? "RateLimited" : "RequestInterval";
            }
            else
            {
                job.CollectionWaitReason = available ? null : "WaitingForWorker";
            }
            job.WaitingForWorker = job.CollectionWaitReason == "WaitingForWorker";
        }
        return hasRequestDelayUntil;
    }
}
