using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentIdentityIndexer(AgentIdentityIndex index, IMongoContext context, IAppPaths paths, SessionArchiveService archives, EventArchiveReader events)
{
    private long archiveReads;
    internal long ArchiveReads => Interlocked.Read(ref archiveReads);

    internal async Task RefreshRoomAsync(Streamer room, CancellationToken ct)
    {
        var generation = AgentIdentityIndex.RoomGeneration(room);
        var uid = room.RoomId.ToString(CultureInfo.InvariantCulture);
        var latest = await context.Collection<BroadcastSession>("sessions")
            .Find(s => s.StreamerId == room.Id && s.ProjectionReady && !s.IsTrashed && !s.IsHidden)
            .SortByDescending(s => s.StartedAtUtc).Project(s => (DateTime?)(s.EndedAtUtc ??
                (s.LastMediaAtUtc > s.StartedAtUtc ? s.LastMediaAtUtc : s.StartedAtUtc))).FirstOrDefaultAsync(ct);
        if (room.IsMonitored || latest is not null)
        {
            var row = AgentIdentityIndex.Row("room", uid, string.IsNullOrWhiteSpace(room.Name) ? uid : room.Name, room.Id, generation, latest ?? room.CreatedAtUtc,
                room.Uid > 0 ? room.Uid.ToString(CultureInfo.InvariantCulture) : "");
            await index.Rows.ReplaceOneAsync(r => r.Id == row.Id, row, new ReplaceOptions { IsUpsert = true }, ct);
        }
        await index.Rows.DeleteManyAsync(r => r.Kind == "room" && r.SourceId == room.Id &&
            (r.Generation != generation || !room.IsMonitored && latest == null), ct);
    }

    internal async Task RefreshSessionAsync(string sessionId, CancellationToken ct)
    {
        await using var guard = await MediaJobExecutionLock.AcquireAsync(paths, "identity-" + AgentArchiveStore.Key(sessionId), ct);
        await RefreshSessionIndexAsync(sessionId, ct);
    }

    internal async Task ReadSessionUsersAsync(string sessionId, Func<IAsyncEnumerable<string>, Task> consume, CancellationToken ct)
    {
        await using var guard = await MediaJobExecutionLock.AcquireAsync(paths, "identity-" + AgentArchiveStore.Key(sessionId), ct);
        var generation = await RefreshSessionIndexAsync(sessionId, ct);
        if (generation is not null)
        {
            await consume(UsersAsync(sessionId, generation, ct));
        }
    }

    private async IAsyncEnumerable<string> UsersAsync(string sessionId, string generation, [EnumeratorCancellation] CancellationToken ct)
    {
        using var cursor = await index.Rows.Find(row => row.Kind == "user" && row.SourceId == sessionId && row.Generation == generation)
            .Project(row => row.SubjectId).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var uid in cursor.Current)
            {
                yield return uid;
            }
        }
    }

    private async Task<string?> RefreshSessionIndexAsync(string sessionId, CancellationToken ct)
    {
        var session = await context.Collection<BroadcastSession>("sessions").Find(s => s.Id == sessionId).FirstOrDefaultAsync(ct);
        var previous = await index.Checkpoints.Find(s => s.Id == sessionId).FirstOrDefaultAsync(ct);
        if (session is null || session.IsHidden || session.IsTrashed || !session.ProjectionReady || session.ArchiveState == SessionArchiveState.Purged)
        {
            await index.Checkpoints.DeleteOneAsync(s => s.Id == sessionId, ct);
            await index.Rows.DeleteManyAsync(r => r.Kind == "user" && r.SourceId == sessionId, ct);
            return null;
        }
        if (session.ArchiveState == SessionArchiveState.InTrash)
        {
            return null;
        }
        var projection = AgentIdentityIndex.Projection(session);
        var projected = SessionGroupingService.Sources(session);
        var files = projected.Select(source => new FileInfo(Path.Combine(MediaPaths.Resolve(paths.RecordsDirectory, source.DirectoryPath), "弹幕", "事件.jsonl"))).ToArray();
        var positions = files.Select(file => file.Exists
            ? new AgentIdentityPosition(file.Length, file.CreationTimeUtc.Ticks, file.LastWriteTimeUtc.Ticks, 0, "")
            : new AgentIdentityPosition(0, 0, 0, 0, "")).ToArray();
        var rebuild = previous is null || projection != previous.Projection || previous.Sources.Length != positions.Length;
        if (!rebuild && positions.Select((p, i) => Unchanged(p, previous!.Sources[i])).All(same => same))
        {
            return previous!.Generation;
        }
        var opened = new EventArchiveSnapshot?[files.Length];
        try
        {
            for (var i = 0; i < files.Length; i++)
            {
                if (files[i].Exists)
                {
                    opened[i] = await events.OpenSnapshotAsync(files[i].DirectoryName!, ct);
                }
                if (rebuild || Unchanged(positions[i], previous!.Sources[i]))
                {
                    continue;
                }
                var old = previous.Sources[i];
                if (old.Committed > 0 && (opened[i] is not { } file || old.Created != positions[i].Created ||
                    file.CommittedLength <= old.Committed || old.Tail != await TailAsync(file, old.Committed, ct)))
                {
                    rebuild = true;
                }
            }
            var generation = rebuild ? Guid.NewGuid().ToString("N") : previous!.Generation;
            if (rebuild && previous is not null)
            {
                await index.Checkpoints.DeleteOneAsync(s => s.Id == session.Id, ct);
            }
            var detail = await archives.GetAnalysisAsync(session.Id, ct);
            var scopes = SessionGroupingService.Sources(detail.Session, detail.DurationMs);
            if (AgentIdentityIndex.Projection(detail.Session) != projection)
            {
                return null;
            }
            var batch = new Dictionary<string, AgentIdentityRow>(StringComparer.Ordinal);
            for (var i = 0; i < files.Length; i++)
            {
                if (opened[i] is not { } file)
                {
                    continue;
                }
                var from = rebuild ? 0 : previous!.Sources[i].Committed;
                var scope = scopes[i];
                if (file.CommittedLength > from)
                {
                    Interlocked.Increment(ref archiveReads);
                    await foreach (var item in EventArchiveReader.ReadSnapshotAsync(file, from, file.CommittedLength, ct))
                    {
                        var offset = item.OffsetMs + scope.StartOffsetMs;
                        if (item.OffsetMs < scope.FromMs || item.OffsetMs >= scope.ToMs || offset < 0 || !double.IsFinite(offset) ||
                            !AnalyticsAudienceIdentity.IsInteraction(item.Kind) || AgentRecordingReads.Normalize(item.UserId) is not { } uid)
                        {
                            continue;
                        }
                        var name = AnalyticsAudienceIdentity.NameOrNull(item.UserName) ?? uid;
                        var seen = session.StartedAtUtc.AddMilliseconds(Math.Min(offset, (DateTime.MaxValue - session.StartedAtUtc).TotalMilliseconds - 1));
                        var row = AgentIdentityIndex.Row("user", uid, name, session.Id, generation, seen);
                        if (!batch.TryGetValue(row.Id, out var existing) || existing.SeenAtUtc < seen)
                        {
                            batch[row.Id] = row;
                        }
                        if (batch.Count >= 512)
                        {
                            await FlushAsync(batch, ct);
                        }
                    }
                }
                positions[i] = positions[i] with { Committed = file.CommittedLength, Tail = await TailAsync(file, file.CommittedLength, ct) };
            }
            await FlushAsync(batch, ct);
            var checkpoint = new AgentIdentityCheckpoint { Id = session.Id, Projection = projection, Generation = generation, Sources = positions };
            await index.Checkpoints.ReplaceOneAsync(s => s.Id == session.Id, checkpoint, new ReplaceOptions { IsUpsert = true }, ct);
            if (rebuild)
            {
                await index.Rows.DeleteManyAsync(r => r.Kind == "user" && r.SourceId == session.Id && r.Generation != generation, ct);
            }
            return generation;
        }
        finally
        {
            foreach (var file in opened)
            {
                if (file is not null)
                {
                    await file.DisposeAsync();
                }
            }
        }
    }

    private static bool Unchanged(AgentIdentityPosition lhs, AgentIdentityPosition rhs) =>
        lhs.Length == rhs.Length && lhs.Created == rhs.Created && lhs.Modified == rhs.Modified;

    private static async Task<string> TailAsync(EventArchiveSnapshot snapshot, long length, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(4096, length)];
        var used = 0;
        while (used < buffer.Length)
        {
            var count = await RandomAccess.ReadAsync(snapshot.Stream.SafeFileHandle, buffer.AsMemory(used), length - buffer.Length + used, ct);
            if (count == 0)
            {
                throw new EndOfStreamException();
            }
            used += count;
        }
        return Convert.ToHexString(SHA256.HashData(buffer));
    }

    private async Task FlushAsync(Dictionary<string, AgentIdentityRow> batch, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return;
        }
        var writes = batch.Values.Select(row => new UpdateOneModel<AgentIdentityRow>(Builders<AgentIdentityRow>.Filter.Eq(r => r.Id, row.Id),
            Builders<AgentIdentityRow>.Update.SetOnInsert(r => r.Kind, row.Kind).SetOnInsert(r => r.Name, row.Name)
                .SetOnInsert(r => r.SortName, row.SortName).SetOnInsert(r => r.SubjectId, row.SubjectId)
                .SetOnInsert(r => r.Generation, row.Generation).SetOnInsert(r => r.SourceId, row.SourceId)
                .SetOnInsert(r => r.Terms, row.Terms).SetOnInsert(r => r.IndexedAtUtc, DateTime.UtcNow)
                .Max(r => r.SeenAtUtc, row.SeenAtUtc)) { IsUpsert = true }).ToArray();
        await index.Rows.BulkWriteAsync(writes, new BulkWriteOptions { IsOrdered = false }, ct);
        batch.Clear();
    }
}
