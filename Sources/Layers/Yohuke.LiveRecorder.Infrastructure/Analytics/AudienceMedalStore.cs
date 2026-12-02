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
            new(keys.Ascending(item => item.Uid).Descending(item => item.ObservedAtUtc).Descending(item => item.Id)),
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
            foreach (var row in observations)
            {
                result.Add(row.Uid, row);
            }
            var missing = batch.Where(uid => !result.ContainsKey(uid)).ToArray();
            if (missing.Length > 0)
            {
                var failures = await LastPerUserAsync(scope & Builders<AudienceMedalSnapshot>.Filter.In(row => row.Uid, missing), ct);
                foreach (var row in failures)
                {
                    result.Add(row.Uid, row);
                }
            }
        }
        return result;
    }

    private Task<List<AudienceMedalSnapshot>> LastPerUserAsync(FilterDefinition<AudienceMedalSnapshot> filter, CancellationToken ct) =>
        Snapshots.Aggregate().Match(filter).SortBy(row => row.Uid).ThenByDescending(row => row.ObservedAtUtc)
            .ThenByDescending(row => row.Id).Group(row => row.Uid, group => group.First()).ToListAsync(ct);

    internal Task<AudienceMedalSnapshot?> AttemptAsync(string id, CancellationToken ct) =>
        Snapshots.Find(row => row.Id == id).FirstOrDefaultAsync(ct)!;

    internal async Task AppendAsync(AudienceMedalSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Status is "Complete" or "Partial" or "WornOnly")
        {
            var previous = await Snapshots.Find(row => row.Uid == snapshot.Uid && row.ObservedAtUtc <= snapshot.ObservedAtUtc
                && row.Status != "Failed" && row.Status != "Hidden").SortByDescending(row => row.ObservedAtUtc)
                .ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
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
}
