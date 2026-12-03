using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Library;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class AudienceMedalCollectionService
{
    private IMongoCollection<BroadcastSession> Sessions => context.Collection<BroadcastSession>("sessions");
    private static FilterDefinition<BroadcastSession> PendingSessions =>
        Builders<BroadcastSession>.Filter.Type(row => row.PendingMedalCollectionAtUtc, BsonType.DateTime);

    private static string SessionJobId(string sessionId) => "session-" + sessionId;

    internal async Task<AudienceMedalJob?> ReadStreamerStatusAsync(string streamerId, CancellationToken ct)
    {
        var sessions = await Sessions.Find(row => row.StreamerId == streamerId && row.State == "Completed" &&
            !row.IsHidden && !row.IsTrashed && row.HasDanmu).SortByDescending(row => row.EndedAtUtc)
            .Limit(32).Project(row => row.Id).ToListAsync(ct);
        return await Jobs.Find(row => row.SessionId != null && sessions.Contains(row.SessionId))
            .SortByDescending(row => row.CreatedAtUtc).FirstOrDefaultAsync(ct);
    }

    internal async Task<(AudienceMedalJob? Job, bool Queued)> QueueStreamerUnderLockAsync(string streamerId,
        PlatformCollectionSettings policy, DateTime? refreshStartedAt, CancellationToken ct, string? ownerId)
    {
        var session = await Sessions.Find(SessionArchiveService.Captured & Builders<BroadcastSession>.Filter.Where(row =>
                row.StreamerId == streamerId && row.State == "Completed" && row.EndedAtUtc != null &&
                row.HasDanmu && row.ArchiveState != SessionArchiveState.Missing))
            .SortByDescending(row => row.EndedAtUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        if (session is null)
        {
            return (null, false);
        }
        var filter = Builders<AudienceMedalJob>.Filter;
        var pending = filter.In(job => job.State, Active);
        if (refreshStartedAt is { } since)
        {
            pending |= filter.Where(job => job.State == "Completed" && job.FinishedAtUtc >= since);
        }
        var existing = await Jobs.Find(filter.Eq(job => job.SessionId, session.Id) & pending).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            return (existing, false);
        }
        var queued = await CreateAsync("Session", null, ownerId, null, ct, session: session, refreshSession: true, policy: policy);
        return (queued, true);
    }

    private async Task QueuePendingSessionsAsync(CancellationToken ct)
    {
        var policy = (await settings.GetAsync(ct)).EffectiveDataCollection();
        if (!policy.MedalsEnabled || !policy.CollectMedalsAfterUpload)
        {
            return;
        }
        var pending = await Sessions.Find(PendingSessions).SortBy(row => row.PendingMedalCollectionAtUtc).Limit(32)
            .Project<BroadcastSession>(Builders<BroadcastSession>.Projection.Include(row => row.Id)
                .Include(row => row.StreamerId).Include(row => row.Title).Include(row => row.PendingMedalCollectionAtUtc)).ToListAsync(ct);
        if (pending.Count == 0)
        {
            return;
        }
        await using var guard = await CommandLockAsync(ct);
        foreach (var session in pending)
        {
            var jobId = SessionJobId(session.Id);
            if (await StreamerAllowsAutomaticMedalsAsync(session.StreamerId, ct) &&
                !await Jobs.Find(job => job.Id == jobId || job.SessionId == session.Id &&
                    (Active.Contains(job.State) || job.State == "Completed" && job.CreatedAtUtc >= session.PendingMedalCollectionAtUtc)).AnyAsync(ct))
            {
                await CreateAsync("Session", null, null, null, ct, session: session);
            }
            await Sessions.UpdateOneAsync(row => row.Id == session.Id && row.PendingMedalCollectionAtUtc == session.PendingMedalCollectionAtUtc,
                Builders<BroadcastSession>.Update.Unset(row => row.PendingMedalCollectionAtUtc), cancellationToken: ct);
        }
    }

    private Task<bool> StreamerAllowsAutomaticMedalsAsync(string streamerId, CancellationToken ct)
    {
        var filter = Builders<Streamer>.Filter;
        return context.Collection<Streamer>("streamers").Find(filter.Where(row => row.Id == streamerId &&
            row.DataCollectionEnabled == true) & filter.Ne(row => row.AutomaticCollection.Medals, false)).AnyAsync(ct);
    }

    private async Task PrepareSessionAsync(AudienceMedalJob job, CancellationToken ct)
    {
        if (!await SourceExistsAsync(job, ct))
        {
            await CancelMissingSourceAsync(job, ct);
            return;
        }
        // A changed projection can invalidate a partially prepared UID list after a restart.
        await identities.ReadSessionUsersAsync(job.SessionId!, async users =>
        {
            await Items.DeleteManyAsync(row => row.JobId == job.Id, ct);
            await PrepareAsync(job, users, ct);
        }, ct);
    }

    private async Task RetireScheduledJobsAsync(CancellationToken ct)
    {
        var retiring = Builders<AudienceMedalJob>.Filter.Where(row => row.Kind == "Scheduled" && Active.Contains(row.State));
        if (!await Jobs.Find(retiring).AnyAsync(ct))
        {
            return;
        }
        await using var guard = await CommandLockAsync(ct);
        var clock = await Clock.Find(row => row.Id == "global").FirstOrDefaultAsync(ct);
        if (clock?.AccountVersion is not null && clock.LeaseUntilUtc > Now)
        {
            retiring &= Builders<AudienceMedalJob>.Filter.Ne(row => row.Id, clock.JobId);
        }
        else if (clock?.JobId is not null && clock.LeaseTokenHash is not null &&
            await Jobs.Find(retiring & Builders<AudienceMedalJob>.Filter.Eq(row => row.Id, clock.JobId)).AnyAsync(ct))
        {
            await ReleaseLeaseAsync(clock, false, ct);
        }
        await Jobs.UpdateManyAsync(retiring, Set.Set(row => row.State, "Cancelled").Set(row => row.FinishedAtUtc, Now),
            cancellationToken: ct);
    }
}
