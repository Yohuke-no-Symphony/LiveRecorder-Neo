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

    /// <summary>为具有采样能力的分析节点签发全站唯一的单 UID 租约。</summary>
    public async Task<AudienceMedalAssignment?> ClaimAsync(string workerId, string credentialHash, CancellationToken ct)
    {
        await using var identity = await WorkerIdentityLock.AcquireAsync(paths, workerId, ct);
        await RequireWorkerAsync(workerId, credentialHash, ct);
        await using var guard = await CommandLockAsync(ct);
        var configured = (await settings.GetAsync(ct)).EffectiveDataCollection();
        if (!configured.MedalsEnabled)
        {
            return null;
        }
        var policy = configured.ToLegacyMedals();
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
        if (clock?.LeaseUntilUtc > Now || clock?.GuardLeaseUntilUtc > Now || clock?.CooldownUntilUtc > Now ||
            clock?.LastRequestAtUtc?.AddSeconds(policy.RequestIntervalSeconds) > Now)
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
            if (job.AccountId is null || !await bilibili.IsMedalAccountValidAsync(job.AccountId, ct))
            {
                await PauseAsync(job, ct);
                continue;
            }
            var token = TranscodeWorkerService.NewSecret();
            var until = Now.AddMinutes(2);
            await Jobs.UpdateOneAsync(row => row.Id == job.Id && (row.State == "Queued" || row.State == "Running"),
                StartCollection(job, Set.Set(row => row.State, "Running").Set(row => row.ExecutingWorkerId, workerId)), cancellationToken: ct);
            await SetClockAsync(ClockUpdate.Set(row => row.JobId, job.Id).Set(row => row.Uid, item.Uid)
                .Set(row => row.WorkerId, workerId).Set(row => row.WorkerCredentialHash, credentialHash)
                .Set(row => row.LeaseTokenHash, TranscodeWorkerService.SecretHash(token))
                .Set(row => row.LeaseUntilUtc, until).Set(row => row.AccountVersion, null)
                .Set(row => row.RateLimitedUntilUtc, null), ct);
            return new(job.Id, item.Uid, token, until);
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
        var clock = await RequireLeaseAsync(workerId, credentialHash, jobId, token, ct);
        var job = await RequireAsync(jobId, ct);
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        if (!policy.MedalsEnabled || clock.AccountVersion is not null || job.State != "Running" || job.Kind == "Scheduled" ||
            !await SourceExistsAsync(job, ct) || await eligibility.SourceAsync(clock.Uid!, job.SessionId, ct, requireCollection: true) is null)
        {
            throw ExpiredLease();
        }
        var account = await bilibili.ReadMedalCredentialsAsync(job.AccountId!, ct);
        if (account is null)
        {
            await PauseAsync(job, ct);
            await ReleaseLeaseAsync(clock, false, ct);
            throw ExpiredLease();
        }
        var now = Now;
        await SetClockAsync(ClockUpdate.Set(row => row.AccountVersion, account.Value.Version).Set(row => row.LastRequestAtUtc, now)
            .Max(row => row.CooldownUntilUtc, now.AddSeconds(policy.RequestIntervalSeconds)), ct);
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
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
        if (clock?.CompletedJobId == jobId && clock.CompletedWorkerId == workerId && clock.CompletedWorkerHash == credentialHash &&
            clock.CompletedTokenHash == TranscodeWorkerService.SecretHash(token))
        {
            return;
        }
        clock = await RequireLeaseAsync(workerId, credentialHash, jobId, token, ct);
        if (clock.AccountVersion is null)
        {
            throw ExpiredLease();
        }
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        var job = await RequireAsync(jobId, ct);
        var active = policy.MedalsEnabled && job.State == "Running" && await SourceExistsAsync(job, ct);
        if (active && result.Status is ("RateLimited" or "AccountUnavailable") &&
            await eligibility.SourceAsync(clock.Uid!, job.SessionId, ct, requireCollection: true) is not null)
        {
            await store.AppendAsync(new()
            {
                Id = TranscodeWorkerService.SecretHash(job.Id + ":" + clock.Uid + ":" + clock.LeaseTokenHash), JobId = job.Id, Uid = clock.Uid!,
                AccountId = job.AccountId!, ObservedAtUtc = Now, Status = "Failed", Error = result.Status
            }, ct);
        }
        if (result.Status == "RateLimited")
        {
            var count = Math.Min(7, clock.RateLimitedAttempts + 1);
            var seconds = Math.Max(policy.RequestIntervalSeconds, result.RetryAfterSeconds ?? 60 * (1 << (count - 1)));
            var until = Now.AddSeconds(seconds);
            await ReleaseLeaseAsync(clock, true, ct, ClockUpdate.Set(row => row.RateLimitedAttempts, count)
                .Max(row => row.CooldownUntilUtc, until).Max(row => row.RateLimitedUntilUtc, until));
            return;
        }
        if (active)
        {
            if (result.Status == "AccountUnavailable")
            {
                await bilibili.ExpireMedalAccountAsync(job.AccountId!, clock.AccountVersion, ct);
                await PauseAsync(job, ct);
            }
            else
            {
                var item = new AudienceMedalWorkItem { Id = job.Id + ":" + clock.Uid, Uid = clock.Uid!, JobId = job.Id };
                if (await eligibility.SourceAsync(item.Uid, job.SessionId, ct, requireCollection: true) is not null)
                {
                    await store.AppendAsync(new()
                    {
                        Id = item.Id, JobId = job.Id, Uid = item.Uid, ObservedAtUtc = Now, AccountId = job.AccountId!,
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
                if (clock.RateLimitedAttempts > 0 && result.Status != "Failed")
                {
                    await SetClockAsync(ClockUpdate.Set(row => row.RateLimitedAttempts, 0), ct);
                }
            }
        }
        await ReleaseLeaseAsync(clock, true, ct);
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

    private async Task<AudienceMedalClock> RequireLeaseAsync(string workerId, string credentialHash, string jobId,
        string token, CancellationToken ct)
    {
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
        if (clock is null || clock.WorkerId != workerId || clock.WorkerCredentialHash != credentialHash ||
            clock.JobId != jobId || clock.LeaseUntilUtc is not { } until || until <= Now || token.Length is < 1 or > 256 ||
            clock.LeaseTokenHash != TranscodeWorkerService.SecretHash(token))
        {
            throw ExpiredLease();
        }
        return clock;
    }

    private Task ReleaseLeaseAsync(AudienceMedalClock clock, bool acknowledge, CancellationToken ct,
        UpdateDefinition<AudienceMedalClock>? additional = null)
    {
        var release = ClockUpdate.Set(row => row.LeaseUntilUtc, null).Set(row => row.LeaseTokenHash, null)
            .Set(row => row.AccountVersion, null);
        if (acknowledge)
        {
            release = release.Set(row => row.CompletedTokenHash, clock.LeaseTokenHash).Set(row => row.CompletedJobId, clock.JobId)
                .Set(row => row.CompletedWorkerHash, clock.WorkerCredentialHash).Set(row => row.CompletedWorkerId, clock.WorkerId);
        }
        return SetClockAsync(additional is null ? release : ClockUpdate.Combine(release, additional), ct);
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
