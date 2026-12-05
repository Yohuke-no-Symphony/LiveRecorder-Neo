using System.Globalization;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class AudienceMedalCollectionService
{
    private IMongoCollection<TranscodeWorker> Workers => context.Collection<TranscodeWorker>("transcodeWorkers");
    private static UpdateDefinitionBuilder<AudienceMedalClock> ClockUpdate => Builders<AudienceMedalClock>.Update;

    /// <summary>为具有采样能力的分析节点签发一个观众采集租约。</summary>
    public async Task<AudienceMedalAssignment?> ClaimAsync(string workerId, string credentialHash, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var configured = (await settings.GetAsync(ct)).EffectiveDataCollection();
        if (!configured.MedalsEnabled)
        {
            return null;
        }
        var policy = configured.ToLegacyMedals();
        var clock = await coordinator.ReadAsync(ct);
        if (coordinator.IsBlocked(clock, workerId))
        {
            return null;
        }
        var jobs = await Jobs.Find(job => (job.State == "Queued" || job.State == "Running")
            && (job.WorkerId == null || job.WorkerId == workerId) && job.Kind != "Scheduled")
            .SortBy(job => job.CreatedAtUtc).Limit(8).ToListAsync(ct);
        foreach (var job in jobs)
        {
            if (!await SourceExistsAsync(job, ct))
            {
                await CancelMissingSourceAsync(job, ct);
                continue;
            }
            var streamerUid = configured.ParallelCollectionEnabled ? await ParallelStreamerUidAsync(job, ct) : null;
            var parallel = streamerUid is not null;
            if (parallel && (worker.Capabilities.ParallelPlatformCollectionVersion < PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION ||
                clock.ParallelLeases.Any(lease => lease.UntilUtc > Now && (lease.WorkerId == workerId || lease.StreamerUid == streamerUid))))
            {
                continue;
            }
            var item = await Items.Find(row => row.JobId == job.Id && row.State == "Pending")
                .SortBy(row => row.Uid).FirstOrDefaultAsync(ct);
            if (item is null)
            {
                await Jobs.UpdateOneAsync(row => row.Id == job.Id && row.Processed == row.Total,
                    Set.Set(row => row.State, "Completed").Set(row => row.FinishedAtUtc, Now), cancellationToken: ct);
                continue;
            }
            var recorded = await store.AttemptAsync(item.Id, ct);
            if (recorded is not null)
            {
                await FinishItemAsync(job, item, recorded.Status, ct, recorded.Error);
                continue;
            }
            if (await eligibility.SourceAsync(item.Uid, job.SessionId, ct, requireCollection: true) is null ||
                !SamplesEveryUser(job) && !(await DueAsync([item.Uid], policy, Now, ct)).Contains(item.Uid))
            {
                await FinishItemAsync(job, item, "Skipped", ct);
                continue;
            }
            var accountId = job.AccountId;
            if (parallel)
            {
                var preferred = job.AutomaticStreamerId is null ? job.AccountId : job.PreferredAccountId;
                accountId = (await coordinator.SelectAccountAsync(bilibili, configured, clock, preferred, true, ct)).Id;
                if (accountId is null)
                {
                    continue;
                }
            }
            else if (accountId is null || !await bilibili.IsMedalAccountValidAsync(accountId, ct))
            {
                await PauseAsync(job, ct);
                continue;
            }
            if (!await coordinator.CanIssueAsync(clock, configured, parallel, workerId, streamerUid ?? "", ct))
            {
                continue;
            }
            var token = TranscodeWorkerService.NewSecret();
            var hash = TranscodeWorkerService.SecretHash(token);
            var now = Now;
            var until = now.AddMinutes(2);
            if (parallel)
            {
                await coordinator.ReserveAsync(clock, new(PlatformCollectionCoordinator.MEDALS, job.Id, workerId,
                    credentialHash, hash, streamerUid!, now, until, accountId, item.Uid), ct);
            }
            await Jobs.UpdateOneAsync(row => row.Id == job.Id && (row.State == "Queued" || row.State == "Running"),
                StartCollection(job, Set.Set(row => row.State, "Running").Set(row => row.ExecutingWorkerId, workerId)
                    .Set(row => row.AccountId, accountId)), cancellationToken: ct);
            if (!parallel)
            {
                await SetClockAsync(ClockUpdate.Set(row => row.JobId, job.Id).Set(row => row.Uid, item.Uid)
                    .Set(row => row.WorkerId, workerId).Set(row => row.WorkerCredentialHash, credentialHash)
                    .Set(row => row.LeaseTokenHash, hash).Set(row => row.LeaseUntilUtc, until)
                    .Set(row => row.AccountVersion, null), ct);
            }
            return new(job.Id, item.Uid, token, until, parallel);
        }
        return null;
    }

    /// <summary>将指定账号的采集凭据一次性交付给当前节点租约。</summary>
    public async Task<AudienceMedalCredentials> ReadCredentialsAsync(string workerId, string credentialHash, string jobId,
        string token, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        var worker = await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var clock = await coordinator.ReadAsync(ct);
        var parallel = RequireLease(clock, workerId, credentialHash, jobId, token);
        var job = await RequireAsync(jobId, ct);
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        var accountVersion = parallel is null ? clock.AccountVersion : parallel.AccountVersion;
        var uid = parallel?.Uid ?? clock.Uid!;
        if (!policy.MedalsEnabled || accountVersion is not null || job.State != "Running" || job.Kind == "Scheduled" ||
            !await SourceExistsAsync(job, ct) || await eligibility.SourceAsync(uid, job.SessionId, ct, requireCollection: true) is null)
        {
            throw ExpiredLease();
        }
        if (parallel is not null && await coordinator.DeferDuringCooldownAsync(clock, parallel, ct) is not null)
        {
            throw ExpiredLease();
        }
        var account = await bilibili.ReadMedalCredentialsAsync(parallel?.AccountId ?? job.AccountId!, ct);
        if (account is null)
        {
            await ReleaseMedalLeaseAsync(clock, parallel, false, ct);
            if (parallel is null)
            {
                await PauseAsync(job, ct);
            }
            throw ExpiredLease();
        }
        var now = Now;
        if (parallel is not null)
        {
            await coordinator.BindAccountVersionAsync(parallel, account.Value.Version, ct);
        }
        else
        {
            await SetClockAsync(ClockUpdate.Set(row => row.AccountVersion, account.Value.Version).Set(row => row.LastRequestAtUtc, now)
                .Max(row => row.CooldownUntilUtc, now.AddSeconds(policy.RequestIntervalSeconds)), ct);
        }
        return account.Value.Credentials with
        {
            RequestIntervalSeconds = worker.Capabilities.AudienceMedalExecutionVersion >= AudienceMedalAssignment.FRACTIONAL_INTERVAL_VERSION
                ? policy.RequestIntervalSeconds
                : Math.Ceiling(policy.RequestIntervalSeconds)
        };
    }

    /// <summary>校验节点回传，将公开观测归档并推进进度或全站退避。</summary>
    public async Task CompleteAsync(string workerId, string credentialHash, string jobId, string token,
        AudienceMedalWorkerResult result, CancellationToken ct)
    {
        ValidateResult(result);
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var clock = await coordinator.ReadAsync(ct);
        var hash = token.Length is > 0 and <= 256 ? TranscodeWorkerService.SecretHash(token) : throw ExpiredLease();
        if (clock.CompletedJobId == jobId && clock.CompletedWorkerId == workerId && clock.CompletedWorkerHash == credentialHash &&
            clock.CompletedTokenHash == hash)
        {
            return;
        }
        if (await Items.Find(row => row.JobId == jobId && row.CompletedTokenHash == hash && row.CompletedWorkerId == workerId &&
            row.CompletedCredentialHash == credentialHash).AnyAsync(ct))
        {
            await coordinator.ReleaseParallelAsync(hash, ct);
            return;
        }
        var parallel = RequireLease(clock, workerId, credentialHash, jobId, token);
        var accountVersion = parallel is null ? clock.AccountVersion : parallel.AccountVersion;
        if (accountVersion is null)
        {
            throw ExpiredLease();
        }
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        var job = await RequireAsync(jobId, ct);
        var uid = parallel?.Uid ?? clock.Uid!;
        var accountId = parallel?.AccountId ?? job.AccountId!;
        var active = policy.MedalsEnabled && job.State == "Running" && await SourceExistsAsync(job, ct);
        if (active && result.Status is ("RateLimited" or "AccountUnavailable") &&
            await eligibility.SourceAsync(uid, job.SessionId, ct, requireCollection: true) is not null)
        {
            await store.AppendAsync(new()
            {
                Id = TranscodeWorkerService.SecretHash(job.Id + ":" + uid + ":" + hash), JobId = job.Id, Uid = uid,
                AccountId = accountId, ObservedAtUtc = Now, Status = "Failed", Error = result.Status
            }, ct);
        }
        if (result.Status == "RateLimited")
        {
            await coordinator.RateLimitedAsync(new(PlatformCollectionCoordinator.MEDALS, jobId, workerId, credentialHash,
                hash, Now, parallel is not null, uid), policy, result.RetryAfterSeconds, ct);
            return;
        }
        if (active)
        {
            if (result.Status == "AccountUnavailable")
            {
                await bilibili.ExpireMedalAccountAsync(accountId, accountVersion, ct);
                if (parallel is null)
                {
                    await PauseAsync(job, ct);
                }
            }
            else
            {
                var item = new AudienceMedalWorkItem { Id = job.Id + ":" + uid, Uid = uid, JobId = job.Id };
                if (await eligibility.SourceAsync(item.Uid, job.SessionId, ct, requireCollection: true) is not null)
                {
                    await store.AppendAsync(new()
                    {
                        Id = item.Id, JobId = job.Id, Uid = item.Uid, ObservedAtUtc = Now, AccountId = accountId,
                        Status = result.Status, Error = result.Status == "Failed" ? result.Error ?? "RequestFailed" : null,
                        Medals = result.Medals.Select(row => new AudienceMedalBadge(row.TargetUid, row.TargetName, row.Name,
                            row.Level, row.Wearing)).ToArray()
                    }, ct);
                    await FinishItemAsync(job, item, result.Status, ct, result.Error);
                }
                else
                {
                    await FinishItemAsync(job, item, "Skipped", ct);
                }
                if (result.Status != "Failed")
                {
                    await coordinator.ResetAfterSuccessAsync(parallel?.IssuedAtUtc ?? clock.LastRequestAtUtc ?? Now, ct);
                }
            }
        }
        await ReleaseMedalLeaseAsync(clock, parallel, true, ct);
    }

    private async Task<TranscodeWorker> RequireWorkerAsync(string workerId, string credentialHash, CancellationToken ct)
    {
        var worker = await Workers.Find(row => row.Id == workerId && row.Enabled && row.Kind == "Analytics").FirstOrDefaultAsync(ct);
        if (worker is null || string.IsNullOrEmpty(credentialHash) ||
            worker.Capabilities.AudienceMedalExecutionVersion < AudienceMedalAssignment.MIN_EXECUTION_VERSION)
        {
            throw new InfrastructureException(MessageCode.REQUEST_UNAUTHORIZED, 401);
        }
        TranscodeWorkerService.RequireCredential(worker, credentialHash);
        return worker;
    }

    private PlatformRequestLease? RequireLease(AudienceMedalClock clock, string workerId, string credentialHash,
        string jobId, string token)
    {
        var hash = token.Length is > 0 and <= 256 ? TranscodeWorkerService.SecretHash(token) : throw ExpiredLease();
        if (PlatformCollectionCoordinator.FindLease(clock, hash) is { } parallel)
        {
            return parallel.Kind == PlatformCollectionCoordinator.MEDALS && parallel.WorkerId == workerId &&
                parallel.CredentialHash == credentialHash && parallel.JobId == jobId && parallel.UntilUtc > Now
                ? parallel : throw ExpiredLease();
        }
        if (clock.WorkerId != workerId || clock.WorkerCredentialHash != credentialHash ||
            clock.JobId != jobId || !(clock.LeaseUntilUtc > Now) || clock.LeaseTokenHash != hash)
        {
            throw ExpiredLease();
        }
        return null;
    }

    private async Task ReleaseMedalLeaseAsync(AudienceMedalClock clock, PlatformRequestLease? parallel, bool acknowledge,
        CancellationToken ct)
    {
        if (parallel is null)
        {
            await ReleaseLeaseAsync(clock, acknowledge, ct);
            return;
        }
        if (acknowledge)
        {
            await coordinator.AcknowledgeMedalAsync(parallel.JobId, parallel.Uid!, parallel.TokenHash, parallel.WorkerId,
                parallel.CredentialHash, ct);
        }
        await coordinator.ReleaseParallelAsync(parallel.TokenHash, ct);
    }

    private Task ReleaseLeaseAsync(AudienceMedalClock clock, bool acknowledge, CancellationToken ct)
    {
        var release = ClockUpdate.Set(row => row.LeaseUntilUtc, null).Set(row => row.LeaseTokenHash, null)
            .Set(row => row.AccountVersion, null);
        if (acknowledge)
        {
            release = release.Set(row => row.CompletedTokenHash, clock.LeaseTokenHash).Set(row => row.CompletedJobId, clock.JobId)
                .Set(row => row.CompletedWorkerHash, clock.WorkerCredentialHash).Set(row => row.CompletedWorkerId, clock.WorkerId);
        }
        return SetClockAsync(release, ct);
    }

    private async Task<string?> ParallelStreamerUidAsync(AudienceMedalJob job, CancellationToken ct)
    {
        var streamerId = job.AutomaticStreamerId;
        if (streamerId is null && job.SessionId is { } sessionId && job.Id == SessionJobId(sessionId))
        {
            streamerId = await Sessions.Find(row => row.Id == sessionId).Project(row => row.StreamerId).FirstOrDefaultAsync(ct);
        }
        if (streamerId is null)
        {
            return null;
        }
        var uid = await context.Collection<Streamer>("streamers").Find(row => row.Id == streamerId)
            .Project(row => row.Uid).FirstOrDefaultAsync(ct);
        return uid > 0 ? uid.ToString(CultureInfo.InvariantCulture) : null;
    }

    private Task<bool> SourceExistsAsync(AudienceMedalJob job, CancellationToken ct)
    {
        if (job.SessionId is not null)
        {
            return Sessions.Find(row => row.Id == job.SessionId && !row.IsTrashed && !row.IsHidden).AnyAsync(ct);
        }
        return job.ReportId is null ? Task.FromResult(true) :
            context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION)
                .Find(row => row.Id == job.ReportId && row.OwnerId == job.OwnerId && row.State == "Completed").AnyAsync(ct);
    }

    private Task CancelMissingSourceAsync(AudienceMedalJob job, CancellationToken ct) =>
        Jobs.UpdateOneAsync(row => row.Id == job.Id, Set.Set(row => row.State, "Cancelled").Set(row => row.FinishedAtUtc, Now),
            cancellationToken: ct);

    private static InfrastructureException ExpiredLease() => new(MessageCode.REQUEST_INVALID, 409);

    private static void ValidateResult(AudienceMedalWorkerResult result)
    {
        if (result.Status is not ("Complete" or "Partial" or "WornOnly" or "Hidden" or "Failed" or "RateLimited" or "AccountUnavailable")
            || result.Medals is null || result.Medals.Length > AudienceMedalWorkerResult.MAX_MEDALS
            || result.Status is ("Hidden" or "Failed" or "RateLimited" or "AccountUnavailable") && result.Medals.Length != 0
            || result.RetryAfterSeconds < 0 || result.RetryAfterSeconds.HasValue && result.Status != "RateLimited"
            || result.Error is not (null or "InvalidResponse" or "ApiError" or "HttpError" or "RequestFailed" or "VisibilityUnknown")
            || result.Error is not null && result.Status != "Failed")
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in result.Medals)
        {
            if (item is null || !long.TryParse(item.TargetUid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0
                || item.TargetUid != uid.ToString(CultureInfo.InvariantCulture) || !seen.Add(item.TargetUid)
                || item.Level is <= 0 or > AudienceMedalWorkerResult.MAX_LEVEL || item.TargetName is null or { Length: > AudienceMedalWorkerResult.MAX_NAME_LENGTH }
                || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > AudienceMedalWorkerResult.MAX_NAME_LENGTH || result.Status == "WornOnly" && !item.Wearing)
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
        }
    }
}
