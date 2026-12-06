using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class PlatformCollectionService
{
    private const string AUTOMATIC_VIDEO_CURSOR_ID = "global";
    private IMongoCollection<PlatformVideoDispatchCursor> VideoDispatch =>
        context.Collection<PlatformVideoDispatchCursor>("platform_video_dispatch");

    private async Task<(PlatformCollectionJob Job, string? AccountId)> SelectAutomaticVideoClaimAsync(
        PlatformCollectionJob first, string? firstAccount, string[] videoKinds, PlatformCollectionSettings policy,
        AudienceMedalClock clock, TranscodeWorker worker, string[] occupied, bool parallel, DateTime now,
        Dictionary<string, bool> automaticParents, CancellationToken ct)
    {
        var previous = await VideoDispatch.Find(row => row.Id == AUTOMATIC_VIDEO_CURSOR_ID)
            .Project(row => row.LastStreamerUid).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(previous))
        {
            return (first, firstAccount);
        }

        var eligible = PendingJobsFilter(videoKinds, now) &
            (JobFilter.Eq(row => row.Provenance!.Origin, "Automatic") |
                (JobFilter.Eq(row => row.Provenance, null) & JobFilter.Ne(row => row.DirectoryJobId, null)));
        if (parallel && occupied.Length > 0)
        {
            eligible &= JobFilter.Nin(row => row.StreamerUid, occupied);
        }
        using var sources = await Jobs.DistinctAsync(row => row.StreamerUid, eligible, cancellationToken: ct);
        var streamers = await sources.ToListAsync(ct);
        foreach (var uid in streamers.OrderBy(uid => string.CompareOrdinal(uid, previous) <= 0)
                     .ThenBy(uid => uid, StringComparer.Ordinal))
        {
            if (uid == first.StreamerUid)
            {
                break;
            }
            await foreach (var candidate in PendingJobsAsync(eligible & JobFilter.Eq(row => row.StreamerUid, uid), null, ct))
            {
                if (!await IsAutomaticAsync(candidate, automaticParents, ct))
                {
                    continue;
                }
                var (ready, accountId) = await CheckClaimAsync(candidate, policy, clock, worker, occupied, parallel, now, ct);
                if (ready)
                {
                    return (candidate, accountId);
                }
            }
        }
        return (first, firstAccount);
    }

    private async Task<(bool Ready, string? AccountId)> CheckClaimAsync(PlatformCollectionJob job,
        PlatformCollectionSettings policy, AudienceMedalClock clock, TranscodeWorker worker, string[] occupied,
        bool parallel, DateTime now, CancellationToken ct)
    {
        if (parallel && (occupied.Contains(job.StreamerUid) ||
            worker.Capabilities.ParallelPlatformCollectionVersion < PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION))
        {
            return (false, null);
        }
        if (!await SourceEnabledAsync(job, ct))
        {
            await FinishAsync(job, "Cancelled", "SourceUnavailable", ct);
            return (false, null);
        }
        if (job.Attempts >= MAX_ATTEMPTS)
        {
            await FinishAsync(job, "Failed", "RequestFailed", ct);
            return (false, null);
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
                return (false, null);
            }
        }
        return (await coordinator.CanIssueAsync(clock, policy, parallel, worker.Id, job.StreamerUid, ct), accountId);
    }

    private async Task<bool> IsAutomaticAsync(PlatformCollectionJob job, Dictionary<string, bool> parents, CancellationToken ct)
    {
        if (job.Provenance is not null)
        {
            return job.Provenance.Origin == "Automatic";
        }
        if (job.DirectoryJobId is not { } directory)
        {
            return false;
        }
        if (!parents.TryGetValue(directory, out var automatic))
        {
            automatic = await Jobs.Find(row => row.Id == directory && row.Provenance!.Origin == "Automatic").AnyAsync(ct);
            parents.Add(directory, automatic);
        }
        return automatic;
    }

    private async Task SaveAutomaticVideoCursorAsync(string streamerUid, CancellationToken ct)
    {
        try
        {
            await VideoDispatch.UpdateOneAsync(row => row.Id == AUTOMATIC_VIDEO_CURSOR_ID,
                Builders<PlatformVideoDispatchCursor>.Update.Set(row => row.LastStreamerUid, streamerUid),
                new UpdateOptions { IsUpsert = true }, ct);
        }
        catch (MongoException error)
        {
            logger.LogWarning("Could not save automatic video collection position ({ErrorType}).", error.GetType().Name);
        }
    }
}
