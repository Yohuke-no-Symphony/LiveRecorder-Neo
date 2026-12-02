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
            row.LastRequestAtUtc, row.RateLimitedAttempts
        }).FirstOrDefaultAsync(ct);
        var policy = (await settings.GetAsync(ct)).AudienceMedals;
        var intervalEnd = clock?.LastRequestAtUtc?.AddSeconds(policy.RequestIntervalSeconds) ?? DateTime.MinValue;
        var cooldown = clock?.CooldownUntilUtc ?? DateTime.MinValue;
        var nextRequest = intervalEnd > cooldown ? intervalEnd : cooldown;
        var rateLimited = clock?.RateLimitedUntilUtc > now ||
            clock?.RateLimitedUntilUtc is null && clock?.RateLimitedAttempts > 0 && cooldown > intervalEnd;
        var capable = await Workers.Find(node => node.Enabled && node.Kind == "Analytics"
            && node.Capabilities.AudienceMedalExecutionVersion >= AudienceMedalAssignment.MIN_EXECUTION_VERSION)
            .Project(node => node.Id).ToListAsync(ct);
        var online = capable.Where(worker => connections.IsOnline(worker) || clock?.LeaseUntilUtc > now && clock.WorkerId == worker)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var job in dispatchable)
        {
            var available = job.WorkerId is null ? online.Count > 0 : online.Contains(job.WorkerId);
            var hasLease = clock?.JobId == job.Id && clock.LeaseUntilUtc > now && clock.WorkerId is { } worker && online.Contains(worker);
            if (hasLease)
            {
                job.CollectionWaitReason = null;
            }
            else if (job.Kind == "Scheduled" && !policy.Enabled)
            {
                job.CollectionWaitReason = "ScheduleDisabled";
            }
            else if (nextRequest > now)
            {
                job.CollectionWaitReason = rateLimited ? "RateLimited" : "RequestInterval";
            }
            else
            {
                job.CollectionWaitReason = available ? null : "WaitingForWorker";
            }
            job.WaitingForWorker = job.CollectionWaitReason == "WaitingForWorker";
        }
        return dispatchable.Any(job => job.CollectionWaitReason is "RateLimited" or "RequestInterval") ? nextRequest : null;
    }
}
