using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>按不可变采集时间保存和查询公开勋章墙观测。</summary>
public sealed class AudienceMedalStore(IMongoContext context)
{
    private IMongoCollection<AudienceMedalSnapshot> Snapshots =>
        context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);

    internal Task EnsureIndexesAsync(CancellationToken ct)
    {
        var keys = Builders<AudienceMedalSnapshot>.IndexKeys;
        return Snapshots.Indexes.CreateManyAsync([
            new(keys.Ascending(item => item.JobId), new CreateIndexOptions { Sparse = true }),
            new(keys.Ascending(item => item.Uid).Descending(item => item.ObservedAtUtc).Descending(item => item.Id)),
            new(keys.Ascending(item => item.Uid).Ascending(item => item.SameStateAsId)
                .Descending(item => item.ObservedAtUtc).Descending(item => item.Id)),
            new(keys.Ascending(item => item.Uid).Ascending("Medals.TargetUid").Descending(item => item.ObservedAtUtc))
        ], ct);
    }

    /// <summary>选取截止时间以内的最近墙状态，失败时沿用前次实际观测。</summary>
    public async Task<IReadOnlyDictionary<string, AudienceMedalSnapshot>> LatestAsync(IReadOnlyCollection<string> uids,
        DateTime cutoffUtc, CancellationToken ct)
    {
        var result = new Dictionary<string, AudienceMedalSnapshot>(StringComparer.Ordinal);
        foreach (var batch in uids.Distinct(StringComparer.Ordinal).Chunk(256))
        {
            var scope = Builders<AudienceMedalSnapshot>.Filter.Where(row => batch.Contains(row.Uid) && row.ObservedAtUtc <= cutoffUtc);
            var observations = await LastPerUserAsync(scope & Builders<AudienceMedalSnapshot>.Filter.Ne(row => row.Status, "Failed"), ct);
            var missing = batch.Except(observations.Select(row => row.Uid)).ToArray();
            if (missing.Length > 0)
            {
                observations.AddRange(await LastPerUserAsync(scope & Builders<AudienceMedalSnapshot>.Filter.In(row => row.Uid, missing), ct));
            }
            await ResolveStatesAsync(observations, ct);
            foreach (var row in observations)
            {
                result.Add(row.Uid, row);
            }
        }
        return result;
    }

    private Task<List<AudienceMedalSnapshot>> LastPerUserAsync(FilterDefinition<AudienceMedalSnapshot> filter, CancellationToken ct) =>
        Snapshots.Aggregate().Match(filter).SortBy(row => row.Uid).ThenByDescending(row => row.ObservedAtUtc)
            .ThenByDescending(row => row.Id).Group(row => row.Uid, group => group.First()).ToListAsync(ct);

    internal async Task<AudienceMedalSnapshot?> AttemptAsync(string id, CancellationToken ct)
    {
        var rows = await Snapshots.Find(row => row.Id == id).ToListAsync(ct);
        await ResolveStatesAsync(rows, ct);
        return rows.SingleOrDefault();
    }

    internal async Task ResolveStatesAsync(List<AudienceMedalSnapshot> rows, CancellationToken ct)
    {
        var ids = rows.Select(row => row.SameStateAsId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return;
        }
        var states = (await Snapshots.Find(row => ids.Contains(row.Id) && row.SameStateAsId == null).ToListAsync(ct))
            .ToDictionary(row => row.Id, StringComparer.Ordinal);
        var missing = rows.Where(row => row.SameStateAsId is { } id && !states.ContainsKey(id)).Select(row => row.Id).ToArray();
        Dictionary<string, AudienceMedalSnapshot>? refreshed = null;
        if (missing.Length > 0)
        {
            var current = await Snapshots.Find(row => missing.Contains(row.Id)).ToListAsync(ct);
            foreach (var row in current)
            {
                if (row.SameStateAsId is { } id && ids.Contains(id) && !states.ContainsKey(id))
                {
                    throw new InvalidDataException("The confirmed medal observation references a missing state.");
                }
            }
            await ResolveStatesAsync(current, ct);
            refreshed = current.ToDictionary(row => row.Id, StringComparer.Ordinal);
        }
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            var row = rows[i];
            if (row.SameStateAsId is not { } id)
            {
                continue;
            }
            if (!states.TryGetValue(id, out var state))
            {
                if (refreshed!.TryGetValue(row.Id, out var replacement))
                {
                    rows[i] = replacement;
                }
                else
                {
                    rows.RemoveAt(i);
                }
                continue;
            }
            if (state.Uid != row.Uid || state.Status != row.Status || state.ObservedAtUtc > row.ObservedAtUtc)
            {
                throw new InvalidDataException("The confirmed medal observation references an invalid state.");
            }
            rows[i] = row with { Medals = state.Medals };
        }
    }

    internal async Task AppendAsync(AudienceMedalSnapshot snapshot, CancellationToken ct)
    {
        var states = Builders<AudienceMedalSnapshot>.Filter.Where(row => row.Uid == snapshot.Uid
            && row.ObservedAtUtc <= snapshot.ObservedAtUtc && row.SameStateAsId == null);
        var last = await LastStateAsync(states, ct);
        if (last is not null && SameState(last, snapshot))
        {
            snapshot = snapshot with { SameStateAsId = last.Id, Medals = [], Changes = [] };
        }
        else if (last is not null && CanCompare(snapshot))
        {
            var previous = CanCompare(last) ? last : await LastStateAsync(states &
                Builders<AudienceMedalSnapshot>.Filter.Where(row => row.Status != "Failed" && row.Status != "Hidden"), ct);
            if (previous is not null)
            {
                snapshot = snapshot with { Changes = AudienceMedalDifference.Compare(previous, snapshot) };
            }
        }
        try
        {
            await Snapshots.InsertOneAsync(snapshot, cancellationToken: ct);
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // 重启后重放的同一次请求已发布。
        }
    }

    private async Task<AudienceMedalSnapshot?> LastStateAsync(FilterDefinition<AudienceMedalSnapshot> filter, CancellationToken ct) =>
        await Snapshots.Find(filter).SortByDescending(row => row.ObservedAtUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);

    private static bool CanCompare(AudienceMedalSnapshot row) => row.Status is "Complete" or "Partial" or "WornOnly";

    private static bool SameState(AudienceMedalSnapshot before, AudienceMedalSnapshot after) =>
        before.Status == after.Status && before.Error == after.Error && before.Medals.Length == after.Medals.Length &&
        before.Medals.OrderBy(badge => badge.TargetUid, StringComparer.Ordinal)
            .SequenceEqual(after.Medals.OrderBy(badge => badge.TargetUid, StringComparer.Ordinal));
}
