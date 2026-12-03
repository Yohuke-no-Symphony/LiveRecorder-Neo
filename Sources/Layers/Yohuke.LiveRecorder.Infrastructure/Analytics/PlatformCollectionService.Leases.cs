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
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
        if (clock?.LeaseUntilUtc > now || clock?.GuardLeaseUntilUtc > now || clock?.CooldownUntilUtc > now ||
            clock?.LastRequestAtUtc?.AddSeconds(policy.RequestIntervalSeconds) > now)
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
        var pending = await Jobs.Find(row => row.IsActive && kinds.Contains(row.Kind) && row.DueAtUtc <= now &&
                (row.LeaseUntilUtc == null || row.LeaseUntilUtc <= now))
            .SortBy(row => row.DueAtUtc).ThenBy(row => row.CreatedAtUtc).Limit(32).ToListAsync(ct);
        foreach (var job in pending)
        {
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
            if (RequiresPlatformAccount(job.Kind) && await SelectValidAccountAsync(policy, ct) is null)
            {
                await UpdateJobAsync(job, JobUpdate.Set(row => row.State, "WaitingForAccount")
                    .Set(row => row.Error, "AccountUnavailable").Set(row => row.DueAtUtc, now.AddMinutes(1)), ct);
                continue;
            }
            var token = TranscodeWorkerService.NewSecret();
            var hash = TranscodeWorkerService.SecretHash(token);
            var until = now + ClaimDuration;
            if (job.Kind is VIDEO_DIRECTORY or VIDEO_COMMENTS)
            {
                until = until.AddSeconds(policy.RequestIntervalSeconds);
            }
            await SetClockAsync(ClockUpdate.Set(row => row.GuardLeaseUntilUtc, until).Set(row => row.GuardLeaseTokenHash, hash)
                .Set(row => row.LastRequestAtUtc, now).Max(row => row.CooldownUntilUtc, now.AddSeconds(policy.RequestIntervalSeconds)), ct);
            var claim = JobUpdate.Set(row => row.State, "Running").Set(row => row.WorkerId, workerId)
                .Set(row => row.WorkerCredentialHash, credentialHash).Set(row => row.LeaseTokenHash, hash)
                .Set(row => row.LeaseUntilUtc, until).Set(row => row.RequestStartedAtUtc, now)
                .Set(row => row.AccountId, null).Set(row => row.AccountVersion, null).Inc(row => row.Attempts, 1);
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
                }, job.Bvid, job.Aid, job.RootRpid, job.DirectoryJobId, job.CommentCursor, AcceptsPageProgress: true);
        }
        return null;
    }

    /// <summary>仅向持有目录或评论租约的节点提供已选平台账号的凭据。</summary>
    public async Task<AudienceMedalCredentials> CredentialsAsync(string workerId, string credentialHash, string jobId,
        string token, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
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
        var account = job.AccountId ?? await SelectValidAccountAsync(policy, ct);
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
        if (!job.IsActive)
        {
            await AcknowledgeAsync(job, hash, cooldown, ct);
            return;
        }
        if (result.Status == "RateLimited")
        {
            var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
            var attempts = Math.Min(7, (clock?.RateLimitedAttempts ?? 0) + 1);
            cooldown = now.AddSeconds(Math.Max(policy.RequestIntervalSeconds, result.RetryAfterSeconds ?? 60 * (1 << (attempts - 1))));
            await SetClockAsync(ClockUpdate.Set(row => row.RateLimitedAttempts, attempts).Max(row => row.RateLimitedUntilUtc, cooldown), ct);
        }
        if (!KindEnabled(policy, job.Kind) || !await SourceEnabledAsync(job, ct))
        {
            await FinishAsync(job, "Cancelled", "SourceUnavailable", ct);
        }
        else if (result.Status is "Complete" or "Running")
        {
            await AcceptAsync(job, result, observedAt, ct);
            await SetClockAsync(ClockUpdate.Set(row => row.RateLimitedAttempts, 0), ct);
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
            await UpdateJobAsync(job, JobUpdate.Set(row => row.State, result.Status == "RateLimited" ? "Running" : "Queued")
                .Set(row => row.Error, result.Error ?? result.Status)
                .Set(row => row.DueAtUtc, result.Status == "RateLimited" ? cooldown : now.AddSeconds(30 * job.Attempts)), ct);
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

    private async Task<string?> SelectValidAccountAsync(PlatformCollectionSettings policy, CancellationToken ct)
    {
        var account = await bilibili.SelectMedalAccountAsync(policy.AccountId, ct);
        return account is not null && await bilibili.IsMedalAccountValidAsync(account, ct) ? account : null;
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

    private Task ReleaseClockAsync(string hash, DateTime cooldown, CancellationToken ct) =>
        Clock.UpdateOneAsync(row => row.Id == "global" && row.GuardLeaseTokenHash == hash,
            ClockUpdate.Set(row => row.GuardLeaseUntilUtc, null).Set(row => row.GuardLeaseTokenHash, null)
                .Set(row => row.LastRequestAtUtc, Now).Max(row => row.CooldownUntilUtc, cooldown), cancellationToken: ct);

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
