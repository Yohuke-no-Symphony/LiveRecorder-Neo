using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Bilibili;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class PlatformCollectionCoordinator(IMongoContext context, TimeProvider time)
{
    internal const string PLATFORM = "Platform";
    internal const string GUARDS = "Guards";
    internal const string MEDALS = "Medals";
    private static readonly UpdateDefinitionBuilder<AudienceMedalClock> Update = Builders<AudienceMedalClock>.Update;
    private IMongoCollection<AudienceMedalClock> Clock => context.Collection<AudienceMedalClock>("audience_medal_clock");
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    internal async Task<AudienceMedalClock> ReadAsync(CancellationToken ct)
    {
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct) ?? new();
        if (clock.PendingDeferral is { } pending)
        {
            await RecoverAsync(pending, ct);
            clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct) ?? new();
        }
        return clock;
    }

    internal bool IsBlocked(AudienceMedalClock clock, string workerId) =>
        clock.LeaseUntilUtc > Now || clock.GuardLeaseUntilUtc > Now || clock.CooldownUntilUtc > Now ||
        clock.RateLimitedUntilUtc > Now || clock.ParallelLeases.Any(lease => lease.WorkerId == workerId && lease.UntilUtc > Now);

    internal async Task<bool> CanIssueAsync(AudienceMedalClock clock, PlatformCollectionSettings policy, bool parallel,
        string workerId, string streamerUid, CancellationToken ct)
    {
        var now = Now;
        var active = clock.ParallelLeases.Where(lease => lease.UntilUtc > now).ToArray();
        if (parallel)
        {
            return !(clock.ExclusiveWaitingUntilUtc > now) && !active.Any(lease =>
                lease.WorkerId == workerId || lease.StreamerUid == streamerUid);
        }
        if (active.Length > 0)
        {
            if (clock.ExclusiveWaitingUntilUtc is null || clock.ExclusiveWaitingUntilUtc <= now.AddSeconds(5))
            {
                clock.ExclusiveWaitingUntilUtc = now.AddSeconds(15);
                await SaveAsync(Update.Set(row => row.ExclusiveWaitingUntilUtc, clock.ExclusiveWaitingUntilUtc), ct);
            }
            return false;
        }
        if (clock.LastRequestAtUtc?.AddSeconds(policy.RequestIntervalSeconds) > now)
        {
            return false;
        }
        if (clock.ExclusiveWaitingUntilUtc is not null)
        {
            await SaveAsync(Update.Set(row => row.ExclusiveWaitingUntilUtc, null), ct);
        }
        return true;
    }

    internal async Task<(string? Id, bool Busy)> SelectAccountAsync(BilibiliService bilibili,
        PlatformCollectionSettings policy, AudienceMedalClock clock, string? pinned, bool parallel, CancellationToken ct)
    {
        var selected = pinned ?? policy.AccountId;
        IEnumerable<string> candidates;
        if (selected is not null || !parallel || policy.CollectionAccountIds.Length == 0)
        {
            var id = await bilibili.SelectMedalAccountAsync(selected, ct);
            candidates = id is null ? [] : [id];
        }
        else
        {
            candidates = policy.CollectionAccountIds.OrderBy(id => clock.AccountLastUsedAtUtc.GetValueOrDefault(id))
                .ThenBy(id => id, StringComparer.Ordinal);
        }
        var busy = false;
        foreach (var id in candidates)
        {
            if (!await bilibili.IsMedalAccountValidAsync(id, ct))
            {
                continue;
            }
            if (parallel && clock.ParallelLeases.Any(lease => lease.AccountId == id && lease.UntilUtc > Now))
            {
                busy = true;
                continue;
            }
            return (id, false);
        }
        return (null, busy);
    }

    internal Task ReserveAsync(AudienceMedalClock clock, PlatformRequestLease lease, CancellationToken ct)
    {
        var now = Now;
        var active = clock.ParallelLeases.Where(row => row.UntilUtc > now).Append(lease).ToList();
        var update = Update.Set(row => row.ParallelLeases, active);
        if (lease.AccountId is { } id)
        {
            clock.AccountLastUsedAtUtc[id] = now;
            update = update.Set(row => row.AccountLastUsedAtUtc, clock.AccountLastUsedAtUtc);
        }
        return SaveAsync(update, ct);
    }

    internal static PlatformRequestLease? FindLease(AudienceMedalClock clock, string hash) =>
        clock.ParallelLeases.FirstOrDefault(lease => lease.TokenHash == hash);

    internal Task BindAccountVersionAsync(PlatformRequestLease lease, string version, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global" && row.ParallelLeases.Any(item => item.TokenHash == lease.TokenHash),
            Update.Set("ParallelLeases.$.AccountVersion", version), cancellationToken: ct);

    internal async Task<DateTime?> PermitAsync(string workerId, string credentialHash, string hash, CancellationToken ct)
    {
        var clock = await ReadAsync(ct);
        var lease = FindLease(clock, hash);
        var now = Now;
        if (lease is null || lease.WorkerId != workerId || lease.CredentialHash != credentialHash || lease.UntilUtc <= now)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID, 409);
        }
        if (await DeferDuringCooldownAsync(clock, lease, ct) is { } cutoff)
        {
            return cutoff;
        }
        if (!await IsRequestReadyAsync(lease, ct))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID, 409);
        }
        await SaveAsync(Update.Max(row => row.LastRequestAtUtc, now), ct);
        return null;
    }

    internal async Task<DateTime?> DeferDuringCooldownAsync(AudienceMedalClock clock, PlatformRequestLease lease, CancellationToken ct)
    {
        if (clock.RateLimitedUntilUtc is not { } cutoff || cutoff <= Now)
        {
            return null;
        }
        await RecordDeferralAsync(new(lease.Kind, lease.JobId, lease.WorkerId, lease.CredentialHash, lease.TokenHash,
            cutoff, true, lease.Uid), null, ct);
        return cutoff;
    }

    internal Task ReleaseParallelAsync(string hash, CancellationToken ct) =>
        SaveAsync(Update.PullFilter(row => row.ParallelLeases, lease => lease.TokenHash == hash), ct);

    internal async Task RateLimitedAsync(PlatformRequestDeferral work, PlatformCollectionSettings policy,
        int? retryAfterSeconds, CancellationToken ct)
    {
        var clock = await ReadAsync(ct);
        var count = Math.Min(7, clock.RateLimitedAttempts + 1);
        var seconds = policy.RateLimitRetryMinutes is { } manual
            ? Math.Max(manual * 60, retryAfterSeconds ?? 0)
            : retryAfterSeconds ?? 60 * (1 << (count - 1));
        var until = Now.AddSeconds(Math.Max(policy.RequestIntervalSeconds, seconds));
        if (clock.RateLimitedUntilUtc is { } existing && existing > until)
        {
            until = existing;
        }
        await RecordDeferralAsync(work with { UntilUtc = until }, count, ct);
    }

    internal Task ResetAfterSuccessAsync(DateTime issuedAt, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global" && row.RateLimitedAttempts > 0 &&
                (row.RateLimitedUntilUtc == null || row.RateLimitedUntilUtc <= issuedAt),
            Update.Set(row => row.RateLimitedAttempts, 0), cancellationToken: ct);

    private async Task RecordDeferralAsync(PlatformRequestDeferral work, int? count, CancellationToken ct)
    {
        var update = Update.Set(row => row.PendingDeferral, work);
        if (count is { } attempts)
        {
            update = update.Set(row => row.RateLimitedAttempts, attempts)
                .Max(row => row.CooldownUntilUtc, work.UntilUtc).Max(row => row.RateLimitedUntilUtc, work.UntilUtc);
        }
        await SaveAsync(update, ct);
        await RecoverAsync(work, ct);
    }

    private async Task RecoverAsync(PlatformRequestDeferral work, CancellationToken ct)
    {
        var release = Update.Set(row => row.PendingDeferral, null);
        switch (work.Kind)
        {
            case PLATFORM:
                await RecoverPlatformAsync(work, ct);
                break;
            case GUARDS:
                await RecoverGuardAsync(work, ct);
                break;
            case MEDALS when work.Parallel:
                await AcknowledgeMedalAsync(work.JobId, work.Uid!, work.TokenHash, work.WorkerId, work.CredentialHash, ct);
                break;
            case MEDALS:
                release = release.Set(row => row.LeaseTokenHash, null).Set(row => row.LeaseUntilUtc, null)
                    .Set(row => row.AccountVersion, null).Set(row => row.CompletedJobId, work.JobId)
                    .Set(row => row.CompletedTokenHash, work.TokenHash).Set(row => row.CompletedWorkerId, work.WorkerId)
                    .Set(row => row.CompletedWorkerHash, work.CredentialHash);
                break;
        }
        if (work.Parallel)
        {
            release = release.PullFilter(row => row.ParallelLeases, lease => lease.TokenHash == work.TokenHash);
        }
        else if (work.Kind != MEDALS)
        {
            release = release.Set(row => row.GuardLeaseUntilUtc, null).Set(row => row.GuardLeaseTokenHash, null);
        }
        await Clock.UpdateOneAsync(row => row.Id == "global" && row.PendingDeferral!.TokenHash == work.TokenHash,
            release, cancellationToken: ct);
    }

    private async Task RecoverPlatformAsync(PlatformRequestDeferral work, CancellationToken ct)
    {
        var jobs = context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var acknowledge = Builders<PlatformCollectionJob>.Update.Set(row => row.CompletedTokenHash, work.TokenHash)
            .Set(row => row.LeaseTokenHash, null).Set(row => row.LeaseUntilUtc, null)
            .Set(row => row.AccountId, null).Set(row => row.AccountVersion, null).Inc(row => row.Attempts, -1);
        var active = await jobs.UpdateOneAsync(row => row.Id == work.JobId && row.LeaseTokenHash == work.TokenHash && row.IsActive,
            acknowledge.Set(row => row.DueAtUtc, work.UntilUtc).Set(row => row.Error, "PlatformCooldown"), cancellationToken: ct);
        if (active.MatchedCount == 0)
        {
            await jobs.UpdateOneAsync(row => row.Id == work.JobId && row.LeaseTokenHash == work.TokenHash, acknowledge,
                cancellationToken: ct);
        }
    }

    private Task RecoverGuardAsync(PlatformRequestDeferral work, CancellationToken ct) =>
        context.Collection<AudienceGuardWork>("audience_guard_work").UpdateOneAsync(
            row => row.Id == work.JobId && row.LeaseTokenHash == work.TokenHash,
            Builders<AudienceGuardWork>.Update.Set(row => row.NextAttemptAtUtc, work.UntilUtc).Inc(row => row.Attempts, -1)
                .Set(row => row.LeaseTokenHash, null).Set(row => row.LeaseUntilUtc, null)
                .Set(row => row.CompletedTokenHash, work.TokenHash).Set(row => row.CompletedWorkerId, work.WorkerId)
                .Set(row => row.CompletedCredentialHash, work.CredentialHash), cancellationToken: ct);

    private Task<bool> IsRequestReadyAsync(PlatformRequestLease lease, CancellationToken ct) => lease.Kind switch
    {
        PLATFORM => context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION).Find(row =>
            row.Id == lease.JobId && row.LeaseTokenHash == lease.TokenHash && row.IsActive &&
            (lease.AccountId == null || row.AccountVersion != null)).AnyAsync(ct),
        GUARDS => context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION)
            .Find(row => row.Id == lease.JobId && row.IsActive).AnyAsync(ct),
        MEDALS when lease.AccountVersion is not null => context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION)
            .Find(row => row.Id == lease.JobId && row.State == "Running").AnyAsync(ct),
        _ => Task.FromResult(false)
    };

    internal Task AcknowledgeMedalAsync(string jobId, string uid, string hash, string workerId, string credentialHash,
        CancellationToken ct) =>
        context.Collection<AudienceMedalWorkItem>("audience_medal_work").UpdateOneAsync(row => row.Id == jobId + ":" + uid,
            Builders<AudienceMedalWorkItem>.Update.Set(row => row.CompletedTokenHash, hash)
                .Set(row => row.CompletedWorkerId, workerId).Set(row => row.CompletedCredentialHash, credentialHash),
            cancellationToken: ct);

    private Task SaveAsync(UpdateDefinition<AudienceMedalClock> update, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global", update, new UpdateOptions { IsUpsert = true }, ct);
}
