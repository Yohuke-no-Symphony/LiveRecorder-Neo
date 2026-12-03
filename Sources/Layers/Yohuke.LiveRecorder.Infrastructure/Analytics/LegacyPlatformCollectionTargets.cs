using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class LegacyPlatformCollectionTargets
{
    internal static async Task InitializeAsync(IMongoContext context, CancellationToken ct)
    {
        var streamers = context.Collection<Streamer>("streamers");
        var filters = Builders<Streamer>.Filter;
        var missing = filters.Eq(streamer => streamer.DataCollectionEnabled, null);
        if (!await streamers.Find(missing).AnyAsync(ct))
        {
            return;
        }
        var update = Builders<Streamer>.Update;
        await streamers.UpdateManyAsync(missing & filters.Where(streamer => streamer.Uid > 0 && streamer.RoomId > 0 &&
                streamer.Enabled && streamer.IsMonitored), update.Set(streamer => streamer.DataCollectionEnabled, true), cancellationToken: ct);

        var sessions = context.Collection<BroadcastSession>("sessions");
        var captured = Builders<BroadcastSession>.Filter.Where(session => session.EndedAtUtc != null && session.ProjectionReady &&
            !session.IsHidden && !session.IsTrashed && (session.ArchiveState == SessionArchiveState.Available ||
                session.HasDanmu && session.ArchiveState == SessionArchiveState.Legacy));
        captured |= Builders<BroadcastSession>.Filter.Where(session => session.EndedAtUtc != null && session.ProjectionReady &&
                        !session.IsHidden && !session.IsTrashed && session.HasDanmu) &
                    Builders<BroadcastSession>.Filter.Exists(session => session.ArchiveState, false);
        using var cursor = await sessions.DistinctAsync(session => session.StreamerId, captured, cancellationToken: ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var ids in cursor.Current.Chunk(128))
            {
                await streamers.UpdateManyAsync(missing & filters.Where(streamer => streamer.Uid > 0 && ids.Contains(streamer.Id)),
                    update.Set(streamer => streamer.DataCollectionEnabled, true), cancellationToken: ct);
            }
        }
        await streamers.UpdateManyAsync(missing, update.Set(streamer => streamer.DataCollectionEnabled, false), cancellationToken: ct);
    }
}
