using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class PlatformCollectionService
{
    /// <summary>领取一个已到期的请求，跨采集类型共用主站节流。</summary>
    public async Task<PlatformCollectionAssignment?> ClaimAsync(string workerId, string credentialHash, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var policy = await PolicyAsync(ct);
        if (policy.WorkerId is { } preferred && preferred != workerId || !policy.FollowersEnabled && !policy.VideosEnabled)
        {
            return null;
        }
        await EnsureIndexesAsync(ct);
        var now = Now;
        var clock = await coordinator.ReadAsync(ct);
        if (coordinator.IsBlocked(clock, workerId))
        {
            return null;
        }
        var kinds = new List<string>();
        if (policy.FollowersEnabled && Supports(worker, FOLLOWERS))
        {
            kinds.Add(FOLLOWERS);
        }
        if (policy.VideosEnabled && Supports(worker, VIDEO_DIRECTORY))
        {
            kinds.Add(VIDEO_DIRECTORY);
            kinds.Add(VIDEO_STATISTICS);
        }
        if (KindEnabled(policy, VIDEO_COMMENTS) && Supports(worker, VIDEO_COMMENTS))
        {
            kinds.Add(VIDEO_COMMENTS);
            kinds.Add(VIDEO_REPLIES);
        }
        if (kinds.Count == 0)
        {
            return null;
        }
        var occupied = clock.ParallelLeases.Where(lease => lease.UntilUtc > now).Select(lease => lease.StreamerUid).ToArray();
        await foreach (var job in PendingJobsAsync(kinds, now, occupied, policy.ParallelCollectionEnabled, ct))
        {
            var parallel = policy.ParallelCollectionEnabled && await IsAutomaticAsync(job, ct);
            if (parallel && (occupied.Contains(job.StreamerUid) ||
                worker.Capabilities.ParallelPlatformCollectionVersion < PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION))
            {
                continue;
            }
            if (!await SourceEnabledAsync(job, ct))
            {
                await FinishAsync(job, "Cancelled", "SourceUnavailable", ct);
                continue;
            }
            if (job.Attempts >= MAX_ATTEMPTS)
            {
                await FinishAsync(job, "Failed", "RequestFailed", ct);
                continue;
            }
            string? accountId = null;
            if (RequiresPlatformAccount(job.Kind))
            {
                var account = await coordinator.SelectAccountAsync(bilibili, policy, clock, job.PaginationAccountId, parallel, ct);
                accountId = account.Id;
                if (accountId is null)
                {
                    if (!account.Busy)
                    {
                        await UpdateJobAsync(job, JobUpdate.Set(row => row.State, "WaitingForAccount")
                            .Set(row => row.Error, "AccountUnavailable").Set(row => row.DueAtUtc, now.AddMinutes(1)), ct);
                    }
                    continue;
                }
            }
            if (!await coordinator.CanIssueAsync(clock, policy, parallel, workerId, job.StreamerUid, ct))
            {
                continue;
            }
            var token = TranscodeWorkerService.NewSecret();
            var hash = TranscodeWorkerService.SecretHash(token);
            var until = now + ClaimDuration;
            if (job.Kind is VIDEO_DIRECTORY or VIDEO_COMMENTS)
            {
                until = until.AddSeconds(policy.RequestIntervalSeconds);
            }
            if (parallel)
            {
                await coordinator.ReserveAsync(clock, new(PlatformCollectionCoordinator.PLATFORM, job.Id, workerId, credentialHash,
                    hash, job.StreamerUid, now, until, accountId), ct);
            }
            else
            {
                await SetClockAsync(ClockUpdate.Set(row => row.GuardLeaseUntilUtc, until).Set(row => row.GuardLeaseTokenHash, hash)
                    .Set(row => row.LastRequestAtUtc, now).Max(row => row.CooldownUntilUtc, now.AddSeconds(policy.RequestIntervalSeconds)), ct);
            }
            var claim = JobUpdate.Set(row => row.State, "Running").Set(row => row.WorkerId, workerId)
                .Set(row => row.WorkerCredentialHash, credentialHash).Set(row => row.LeaseTokenHash, hash)
                .Set(row => row.LeaseUntilUtc, until).Set(row => row.RequestStartedAtUtc, now)
                .Set(row => row.AccountId, accountId).Set(row => row.AccountVersion, null).Inc(row => row.Attempts, 1);
            if (parallel && RequiresPlatformAccount(job.Kind))
            {
                claim = claim.Set(row => row.PaginationAccountId, accountId);
            }
            if (job.CollectionStartedAtUtc is null && job.RequestStartedAtUtc is null)
            {
                claim = claim.Set(row => row.CollectionStartedAtUtc, now);
            }
            await UpdateJobAsync(job, claim, ct);
            if (job.Kind == VIDEO_REPLIES)
            {
                var threadId = ThreadId(job, job.RootRpid!);
                await Threads.UpdateOneAsync(row => row.Id == threadId,
                    ThreadUpdate.Max(row => row.LastAttemptedAtUtc, now), cancellationToken: ct);
            }
            return new(job.Id, job.Kind, job.StreamerUid, token, until, policy.RequestIntervalSeconds, job.Page,
                job.Kind switch
                {
                    VIDEO_COMMENTS => PlatformCollectionAssignment.COMMENT_ROOT_PAGE_SIZE,
                    VIDEO_REPLIES => PlatformCollectionAssignment.COMMENT_PAGE_SIZE,
                    _ => PAGE_SIZE
                }, job.Bvid, job.Aid, job.RootRpid, job.DirectoryJobId, job.CommentCursor, AcceptsPageProgress: true,
                RequiresRequestPermit: parallel);
        }
        return null;
    }

    private async IAsyncEnumerable<PlatformCollectionJob> PendingJobsAsync(List<string> kinds, DateTime now,
        string[] occupied, bool parallelEnabled, [EnumeratorCancellation] CancellationToken ct)
    {
        var eligible = JobFilter.Where(row => row.IsActive && kinds.Contains(row.Kind) && row.DueAtUtc <= now &&
            (row.LeaseUntilUtc == null || row.LeaseUntilUtc <= now));
        if (occupied.Length > 0)
        {
            eligible &= JobFilter.Nin(row => row.StreamerUid, occupied) | JobFilter.Ne(row => row.Provenance!.Origin, "Automatic");
        }
        using var pending = await Jobs.Find(eligible, new FindOptions { BatchSize = 32 })
            .SortBy(row => row.DueAtUtc).ThenBy(row => row.CreatedAtUtc).ThenBy(row => row.Id)
            .Limit(parallelEnabled ? null : 32).ToCursorAsync(ct);
        while (await pending.MoveNextAsync(ct))
        {
            foreach (var job in pending.Current)
            {
                yield return job;
            }
        }
    }

    /// <summary>仅向持有目录或评论租约的节点提供已选平台账号的凭据。</summary>
    public async Task<AudienceMedalCredentials> CredentialsAsync(string workerId, string credentialHash, string jobId,
        string token, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var clock = await coordinator.ReadAsync(ct);
        var job = await Jobs.Find(row => row.Id == jobId).FirstOrDefaultAsync(ct);
        var hash = LeaseHash(token);
        if (!HasLease(job, workerId, credentialHash, hash) || !job!.IsActive || !Supports(worker, job.Kind) ||
            !RequiresPlatformAccount(job.Kind) || !await SourceEnabledAsync(job, ct))
        {
            throw Invalid(409);
        }
        var policy = await PolicyAsync(ct);
        if (!KindEnabled(policy, job.Kind) || policy.WorkerId is { } preferred && preferred != workerId)
        {
            throw Invalid(409);
        }
        if (PlatformCollectionCoordinator.FindLease(clock, hash) is { } parallel &&
            await coordinator.DeferDuringCooldownAsync(clock, parallel, ct) is not null)
        {
            throw Invalid(409);
        }
        var account = job.AccountId ?? (await coordinator.SelectAccountAsync(bilibili, policy, clock, job.PaginationAccountId, false, ct)).Id;
        var credentials = account is null ? null : await bilibili.ReadMedalCredentialsAsync(account, ct);
        if (credentials is null || job.AccountVersion is { } version && credentials.Value.Version != version)
        {
            await UpdateJobAsync(job, JobUpdate.Set(row => row.State, "WaitingForAccount")
                .Set(row => row.Error, "AccountUnavailable").Set(row => row.DueAtUtc, Now.AddMinutes(1))
                .Set(row => row.LeaseUntilUtc, null).Set(row => row.LeaseTokenHash, null).Inc(row => row.Attempts, -1), ct);
            await ReleaseClockAsync(hash, Now.AddSeconds(policy.RequestIntervalSeconds), ct);
            throw new InfrastructureException(MessageCode.BILIBILI_ACCOUNT_UNAVAILABLE, 409);
        }
        await UpdateJobAsync(job, JobUpdate.Set(row => row.AccountId, account)
            .Set(row => row.AccountVersion, credentials.Value.Version), ct);
        return credentials.Value.Credentials with { RequestIntervalSeconds = policy.RequestIntervalSeconds };
    }

    /// <summary>验证租约和结果范围，推进分页、发布观测或记录限流。</summary>
    public async Task CompleteAsync(string workerId, string credentialHash, string jobId, string token,
        PlatformCollectionResult result, CancellationToken ct)
    {
        Validate(result);
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var clock = await coordinator.ReadAsync(ct);
        var job = await Jobs.Find(row => row.Id == jobId).FirstOrDefaultAsync(ct);
        var hash = LeaseHash(token);
        if (job?.CompletedTokenHash == hash && job.WorkerId == workerId && job.WorkerCredentialHash == credentialHash)
        {
            var replayPolicy = await PolicyAsync(ct);
            var replayCooldown = Now.AddSeconds(replayPolicy.RequestIntervalSeconds);
            if (job.LeaseTokenHash == hash)
            {
                await AcknowledgeAsync(job, hash, replayCooldown, ct);
            }
            else
            {
                await ReleaseClockAsync(hash, replayCooldown, ct);
            }
            return;
        }
        if (!Supports(worker, result.Kind) || !HasLease(job, workerId, credentialHash, hash) || job!.Kind != result.Kind)
        {
            throw Invalid(409);
        }
        if (job.IsActive && RequiresPlatformAccount(job.Kind) && result.Status is ("Complete" or "Running") && job.AccountVersion is null)
        {
            throw Invalid(409);
        }
        var policy = await PolicyAsync(ct);
        var now = Now;
        var observedAt = result.ObservedAtUtc.Kind == DateTimeKind.Utc &&
            result.ObservedAtUtc >= (job.RequestStartedAtUtc ?? now).AddMinutes(-2) &&
            result.ObservedAtUtc <= now ? result.ObservedAtUtc : now;
        var cooldown = now.AddSeconds(policy.RequestIntervalSeconds);
        if (result.Status == "RateLimited")
        {
            if (job.IsActive && (!KindEnabled(policy, job.Kind) || !await SourceEnabledAsync(job, ct)))
            {
                await FinishAsync(job, "Cancelled", "SourceUnavailable", ct);
            }
            await coordinator.RateLimitedAsync(new(PlatformCollectionCoordinator.PLATFORM, job.Id, workerId, credentialHash,
                hash, now, PlatformCollectionCoordinator.FindLease(clock, hash) is not null), policy, result.RetryAfterSeconds, ct);
            return;
        }
        if (!job.IsActive)
        {
            await AcknowledgeAsync(job, hash, cooldown, ct);
            return;
        }
        if (!KindEnabled(policy, job.Kind) || !await SourceEnabledAsync(job, ct))
        {
            await FinishAsync(job, "Cancelled", "SourceUnavailable", ct);
        }
        else if (result.Status is "Complete" or "Running")
        {
            await AcceptAsync(job, result, observedAt, ct);
            await coordinator.ResetAfterSuccessAsync(job.RequestStartedAtUtc ?? now, ct);
        }
        else if (result.Status == "Unavailable" && job.Kind != VIDEO_DIRECTORY &&
            result.Error is not ("AuthenticationRequired" or "AccountUnavailable"))
        {
            await AcceptAsync(job, result, observedAt, ct);
        }
        else if (result.Error is ("AccountUnavailable" or "AuthenticationRequired") && RequiresPlatformAccount(job.Kind))
        {
            if (result.Error == "AuthenticationRequired" && job.AccountId is { } account && job.AccountVersion is { } version)
            {
                await bilibili.ExpireMedalAccountAsync(account, version, ct);
            }
            await UpdateJobAsync(job, JobUpdate.Set(row => row.State, "WaitingForAccount").Set(row => row.Attempts, 0)
                .Set(row => row.DueAtUtc, now.AddMinutes(5)).Set(row => row.Error, result.Error), ct);
        }
        else if (result.Status != "Unavailable" && result.Error != "InvalidResponse" && job.Attempts < MAX_ATTEMPTS)
        {
            await UpdateJobAsync(job, JobUpdate.Set(row => row.State, "Queued")
                .Set(row => row.Error, result.Error ?? result.Status)
                .Set(row => row.DueAtUtc, now.AddSeconds(30 * job.Attempts)), ct);
        }
        else
        {
            await FinishAsync(job, "Failed", result.Error ?? result.Status, ct);
        }
        await AcknowledgeAsync(job, hash, cooldown, ct);
    }

    private async Task AcknowledgeAsync(PlatformCollectionJob job, string hash, DateTime cooldown, CancellationToken ct)
    {
        await UpdateJobAsync(job, JobUpdate.Set(row => row.CompletedTokenHash, hash).Set(row => row.LeaseTokenHash, null)
            .Set(row => row.LeaseUntilUtc, null).Set(row => row.AccountId, null).Set(row => row.AccountVersion, null), ct);
        await ReleaseClockAsync(hash, cooldown, ct);
    }

    private bool HasLease(PlatformCollectionJob? job, string workerId, string credentialHash, string hash) =>
        job is not null && job.WorkerId == workerId && job.WorkerCredentialHash == credentialHash &&
        job.LeaseTokenHash == hash && job.LeaseUntilUtc > Now;

    private static string LeaseHash(string token) => token.Length is > 0 and <= 256 ? TranscodeWorkerService.SecretHash(token) : throw Invalid();

    private async Task<bool> IsAutomaticAsync(PlatformCollectionJob job, CancellationToken ct)
    {
        if (job.Provenance is not null)
        {
            return job.Provenance.Origin == "Automatic";
        }
        return job.DirectoryJobId is { } directory &&
            await Jobs.Find(row => row.Id == directory && row.Provenance!.Origin == "Automatic").AnyAsync(ct);
    }

    private async Task<TranscodeWorker> RequireWorkerAsync(string id, string credentialHash, CancellationToken ct)
    {
        var worker = await Workers.Find(row => row.Id == id && row.Kind == "Analytics" && row.Enabled).FirstOrDefaultAsync(ct);
        if (worker is null || worker.Capabilities.PlatformCollectionExecutionVersion < PlatformCollectionAssignment.EXECUTION_VERSION)
        {
            throw new InfrastructureException(MessageCode.REQUEST_UNAUTHORIZED, 401);
        }
        TranscodeWorkerService.RequireCredential(worker, credentialHash);
        return worker;
    }

    private static bool RequiresPlatformAccount(string kind) => kind is VIDEO_DIRECTORY or VIDEO_COMMENTS or VIDEO_REPLIES;

    private static bool Supports(TranscodeWorker worker, string kind) =>
        worker.Capabilities.PlatformCollectionExecutionVersion >= PlatformCollectionAssignment.EXECUTION_VERSION &&
        (kind switch
        {
            FOLLOWERS => worker.Capabilities.PlatformFollowerExecutionVersion >= PlatformCollectionAssignment.EXECUTION_VERSION,
            VIDEO_DIRECTORY or VIDEO_STATISTICS => worker.Capabilities.PlatformVideoExecutionVersion >= PlatformCollectionAssignment.EXECUTION_VERSION,
            VIDEO_COMMENTS or VIDEO_REPLIES => worker.Capabilities.PlatformCommentExecutionVersion >= PlatformCollectionAssignment.COMMENT_EXECUTION_VERSION,
            _ => false
        });

    private Task SetClockAsync(UpdateDefinition<AudienceMedalClock> update, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global", update, new UpdateOptions { IsUpsert = true }, ct);

    private async Task ReleaseClockAsync(string hash, DateTime cooldown, CancellationToken ct)
    {
        await Clock.UpdateOneAsync(row => row.Id == "global" && row.GuardLeaseTokenHash == hash,
            ClockUpdate.Set(row => row.GuardLeaseUntilUtc, null).Set(row => row.GuardLeaseTokenHash, null)
                .Set(row => row.LastRequestAtUtc, Now).Max(row => row.CooldownUntilUtc, cooldown), cancellationToken: ct);
        await coordinator.ReleaseParallelAsync(hash, ct);
    }

    /// <summary>校验并行租约的请求许可，冷却时延期原任务并返回截止时间。</summary>
    public async Task<DateTime?> PermitRequestAsync(string workerId, string credentialHash, string token, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await Workers.Find(row => row.Id == workerId && row.Kind == "Analytics" && row.Enabled).FirstOrDefaultAsync(ct);
        if (worker is null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_UNAUTHORIZED, 401);
        }
        TranscodeWorkerService.RequireCredential(worker, credentialHash);
        await using var guard = await CommandLockAsync(ct);
        return await coordinator.PermitAsync(workerId, credentialHash, LeaseHash(token), ct);
    }

    private Task UpdateJobAsync(PlatformCollectionJob job, UpdateDefinition<PlatformCollectionJob> update, CancellationToken ct) =>
        Jobs.UpdateOneAsync(row => row.Id == job.Id, update, cancellationToken: ct);

    private async Task FinishAsync(PlatformCollectionJob job, string state, string? error, CancellationToken ct)
    {
        if (error is not null)
        {
            logger.LogWarning("Platform collection {Kind} {JobId} ended in {State} ({Code})", job.Kind, job.Id, state, error);
        }
        var finishedAt = Now;
        var update = JobUpdate.Set(row => row.State, state).Set(row => row.IsActive, false)
            .Set(row => row.Error, error).Set(row => row.FinishedAtUtc, finishedAt);
        if (state == "Completed")
        {
            update = update.Set(row => row.PublishedAtUtc, finishedAt);
        }
        await UpdateJobAsync(job, update, ct);
    }
}
