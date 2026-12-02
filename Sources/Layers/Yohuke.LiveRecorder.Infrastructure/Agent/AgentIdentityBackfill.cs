using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentIdentityBackfill(CurrentInstanceStorage instance, IMongoContext context, AgentIdentityIndex index,
    AgentIdentityIndexer indexer, AgentIdentityChanges changes, ILogger<AgentIdentityBackfill> logger) : BackgroundService
{
    private const int BATCH_SIZE = 48;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await instance.WaitForReadyAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await index.EnsureIndexesAsync(ct);
                break;
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Unable to initialize the audience identity indexes");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
        await Task.WhenAll(SweepAsync(ct), FollowAsync(ct), FollowLiveAsync(ct));
    }

    private async Task FollowLiveAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var live = await context.Collection<BroadcastSession>("sessions")
                    .Find(s => s.EndedAtUtc == null && s.ProjectionReady && !s.IsHidden && !s.IsTrashed,
                        new FindOptions { BatchSize = BATCH_SIZE }).Project(s => s.Id).ToCursorAsync(ct);
                while (await live.MoveNextAsync(ct))
                {
                    foreach (var id in live.Current)
                    {
                        changes.Notify("session", id);
                    }
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Unable to reconcile live audience identities");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task FollowAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var (kind, id) = await changes.NextAsync(ct);
            try
            {
                if (kind == "streamer")
                {
                    if (await context.Collection<Streamer>("streamers").Find(s => s.Id == id).FirstOrDefaultAsync(ct) is { } room)
                    {
                        await indexer.RefreshRoomAsync(room, ct);
                    }
                    else
                    {
                        await index.Rows.DeleteManyAsync(row => row.Kind == "room" && row.SourceId == id, ct);
                    }
                }
                else
                {
                    await indexer.RefreshSessionAsync(id, ct);
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Unable to refresh identities for {Kind} {Id}", kind, id);
            }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        var nextPrune = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var rooms = await context.Collection<Streamer>("streamers").Find(FilterDefinition<Streamer>.Empty,
                    new FindOptions { BatchSize = BATCH_SIZE }).SortBy(s => s.Id).ToCursorAsync(ct);
                while (await rooms.MoveNextAsync(ct))
                {
                    foreach (var room in rooms.Current)
                    {
                        await indexer.RefreshRoomAsync(room, ct);
                    }
                }
                using var sessions = await context.Collection<BroadcastSession>("sessions").Find(FilterDefinition<BroadcastSession>.Empty,
                    new FindOptions { BatchSize = BATCH_SIZE }).SortBy(s => s.Id).Project(s => s.Id).ToCursorAsync(ct);
                while (await sessions.MoveNextAsync(ct))
                {
                    foreach (var session in sessions.Current)
                    {
                        try
                        {
                            await indexer.RefreshSessionAsync(session, ct);
                        }
                        catch (Exception error) when (!ct.IsCancellationRequested)
                        {
                            logger.LogWarning(error, "Unable to index identities for {SessionId}", session);
                        }
                    }
                }
                if (DateTime.UtcNow >= nextPrune)
                {
                    await PruneMissingAsync(ct);
                    nextPrune = DateTime.UtcNow.AddHours(1);
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Audience identity reconciliation will retry");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    private async Task PruneMissingAsync(CancellationToken ct)
    {
        using var sessions = await index.Checkpoints.Find(FilterDefinition<AgentIdentityCheckpoint>.Empty,
            new FindOptions { BatchSize = 128 }).Project(item => item.Id).ToCursorAsync(ct);
        while (await sessions.MoveNextAsync(ct))
        {
            var ids = sessions.Current.ToArray();
            var found = await context.Collection<BroadcastSession>("sessions").Find(s => ids.Contains(s.Id)).Project(s => s.Id).ToListAsync(ct);
            foreach (var id in ids.Except(found))
            {
                await indexer.RefreshSessionAsync(id, ct);
            }
        }
        using var rooms = await index.Rows.Find(row => row.Kind == "room", new FindOptions { BatchSize = 128 })
            .Project(row => row.SourceId).ToCursorAsync(ct);
        while (await rooms.MoveNextAsync(ct))
        {
            var ids = rooms.Current.Distinct().ToArray();
            var found = await context.Collection<Streamer>("streamers").Find(s => ids.Contains(s.Id)).Project(s => s.Id).ToListAsync(ct);
            var missing = ids.Except(found).ToArray();
            if (missing.Length > 0)
            {
                await index.Rows.DeleteManyAsync(row => row.Kind == "room" && missing.Contains(row.SourceId), ct);
            }
        }
    }
}
