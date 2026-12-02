using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class AudienceMedalCollectionService
{
    private IMongoCollection<BroadcastSession> Sessions => context.Collection<BroadcastSession>("sessions");
    private static FilterDefinition<BroadcastSession> PendingSessions =>
        Builders<BroadcastSession>.Filter.Type(row => row.PendingMedalCollectionAtUtc, BsonType.DateTime);

    private static string SessionJobId(string sessionId) => "session-" + sessionId;

    private async Task QueuePendingSessionsAsync(CancellationToken ct)
    {
        var pending = await Sessions.Find(PendingSessions).SortBy(row => row.PendingMedalCollectionAtUtc).Limit(32)
            .Project<BroadcastSession>(Builders<BroadcastSession>.Projection.Include(row => row.Id)
                .Include(row => row.Title).Include(row => row.PendingMedalCollectionAtUtc)).ToListAsync(ct);
        foreach (var session in pending)
        {
            var jobId = SessionJobId(session.Id);
            if (!await Jobs.Find(job => job.Id == jobId).AnyAsync(ct))
            {
                await CreateAsync("Session", null, null, null, ct, session: session);
            }
            await Sessions.UpdateOneAsync(row => row.Id == session.Id && row.PendingMedalCollectionAtUtc == session.PendingMedalCollectionAtUtc,
                Builders<BroadcastSession>.Update.Unset(row => row.PendingMedalCollectionAtUtc), cancellationToken: ct);
        }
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
