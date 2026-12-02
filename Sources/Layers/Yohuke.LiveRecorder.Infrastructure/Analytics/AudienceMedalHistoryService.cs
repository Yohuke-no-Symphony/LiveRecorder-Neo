using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>按当前录像可见性和查询截止时间提供本地勋章墙历史。</summary>
public sealed class AudienceMedalHistoryService(IMongoContext context, AudienceMedalEligibility eligibility, AudienceMedalStore store)
{
    private const int PAGE_SIZE = 20;
    private IMongoCollection<AudienceMedalSnapshot> Snapshots => context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);

    /// <summary>按时间顺序读取指定观众截至查询时的观测标记。</summary>
    public async Task<IReadOnlyList<AudienceMedalTimelineMarker>> ReadTimelineAsync(string uid, DateTime cutoffUtc, CancellationToken ct)
    {
        await RequireSourceAsync(uid, ct);
        return await Snapshots.Find(item => item.Uid == uid && item.ObservedAtUtc <= cutoffUtc && item.SameStateAsId == null)
            .SortBy(item => item.ObservedAtUtc).ThenBy(item => item.Id)
            .Project(item => new AudienceMedalTimelineMarker(item.Id, item.ObservedAtUtc, item.Status))
            .ToListAsync(ct);
    }

    /// <summary>取指定观众的观测页，可按时间段与牌子所属主播筛选。</summary>
    public async Task<AudienceMedalHistoryPage> ReadAsync(string uid, int page, DateTime cutoffUtc,
        DateTime? fromUtc, DateTime? toUtc, string? streamerUid, CancellationToken ct)
    {
        if (page is < 1 or > int.MaxValue / PAGE_SIZE || fromUtc >= toUtc ||
            streamerUid is not null && AgentRecordingReads.Normalize(streamerUid) != streamerUid)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var source = await RequireSourceAsync(uid, ct);
        var filter = Builders<AudienceMedalSnapshot>.Filter.Where(item => item.Uid == uid && item.ObservedAtUtc <= cutoffUtc);
        if (fromUtc is { } start)
        {
            filter &= Builders<AudienceMedalSnapshot>.Filter.Gte(item => item.ObservedAtUtc, start);
        }
        if (toUtc is { } end)
        {
            filter &= Builders<AudienceMedalSnapshot>.Filter.Lt(item => item.ObservedAtUtc, end);
        }
        var query = Snapshots.Aggregate().Match(filter).SortByDescending(item => item.ObservedAtUtc).ThenByDescending(item => item.Id);
        var matching = streamerUid is null ? query : MatchStreamer(query, uid, streamerUid);
        var total = streamerUid is null ? await Snapshots.CountDocumentsAsync(filter, cancellationToken: ct) :
            (await matching.Count().FirstOrDefaultAsync(ct))?.Count ?? 0;
        var rows = await matching.Skip((page - 1) * PAGE_SIZE).Limit(PAGE_SIZE).ToListAsync(ct);
        await store.ResolveStatesAsync(rows, ct);
        return new(rows.Select(row => ToItem(row, streamerUid)).ToArray(), page, PAGE_SIZE, total,
            (long)page * PAGE_SIZE < total ? page + 1 : null, [source]);
    }

    private static IAggregateFluent<AudienceMedalSnapshot> MatchStreamer(IAggregateFluent<AudienceMedalSnapshot> query,
        string uid, string streamerUid)
    {
        return query.AppendStage<AudienceMedalSnapshot>(new BsonDocument("$lookup", new BsonDocument
            {
                { "from", AudienceMedalSnapshot.COLLECTION }, { "localField", nameof(AudienceMedalSnapshot.SameStateAsId) },
                { "foreignField", "_id" }, { "as", "_matchingState" },
                { "pipeline", new BsonArray
                    {
                        new BsonDocument("$match", new BsonDocument { { "Uid", uid }, { "Medals.TargetUid", streamerUid } }),
                        new BsonDocument("$project", new BsonDocument("_id", 1))
                    }
                }
            }))
            .AppendStage<AudienceMedalSnapshot>(new BsonDocument("$match", new BsonDocument("$or", new BsonArray
            {
                new BsonDocument("Medals.TargetUid", streamerUid), new BsonDocument("Changes.TargetUid", streamerUid),
                new BsonDocument("_matchingState.0", new BsonDocument("$exists", true))
            })))
            .AppendStage<AudienceMedalSnapshot>(new BsonDocument("$unset", "_matchingState"));
    }

    /// <summary>比较同一观众截至指定时间已发布的两次可用快照。</summary>
    public async Task<AudienceMedalComparison> CompareAsync(string uid, string beforeId, string afterId,
        DateTime cutoffUtc, CancellationToken ct)
    {
        var source = await RequireSourceAsync(uid, ct);
        if (string.IsNullOrWhiteSpace(beforeId) || string.IsNullOrWhiteSpace(afterId) || beforeId == afterId)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var ids = new[] { beforeId, afterId };
        var rows = await Snapshots.Find(item => item.Uid == uid && ids.Contains(item.Id) && item.ObservedAtUtc <= cutoffUtc).ToListAsync(ct);
        await store.ResolveStatesAsync(rows, ct);
        var before = rows.Find(item => item.Id == beforeId);
        var after = rows.Find(item => item.Id == afterId);
        if (before is null || after is null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_ENDPOINT_NOT_FOUND, 404);
        }
        if (before.ObservedAtUtc > after.ObservedAtUtc || !IsComparable(before) || !IsComparable(after))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return new(before.Id, after.Id, before.ObservedAtUtc, after.ObservedAtUtc, AudienceMedalDifference.Compare(before, after), [source]);
    }

    /// <summary>读取指定观众可见的一次观测及其录像来源。</summary>
    public async Task<(AudienceMedalHistoryItem Item, string Source)> ReadObservationAsync(string uid,
        string snapshotId, DateTime cutoffUtc, CancellationToken ct)
    {
        var source = await RequireSourceAsync(uid, ct);
        var rows = await Snapshots.Find(item => item.Uid == uid && item.Id == snapshotId && item.ObservedAtUtc <= cutoffUtc).ToListAsync(ct);
        await store.ResolveStatesAsync(rows, ct);
        var row = rows.SingleOrDefault() ?? throw new InfrastructureException(MessageCode.REQUEST_ENDPOINT_NOT_FOUND, 404);
        return (ToItem(row, null), source);
    }

    private static bool IsComparable(AudienceMedalSnapshot value) => value.Status is "Complete" or "Partial" or "WornOnly";

    private static AudienceMedalHistoryItem ToItem(AudienceMedalSnapshot row, string? streamerUid) =>
        new(row.Id, row.Uid, row.ObservedAtUtc, row.Status, row.Medals.Where(item => streamerUid is null || item.TargetUid == streamerUid).ToArray(),
            row.Changes.Where(change => streamerUid is null || change.TargetUid == streamerUid).ToArray(),
            row.Status == "Failed" ? row.Error : null);

    private async Task<string> RequireSourceAsync(string uid, CancellationToken ct)
    {
        if (AgentRecordingReads.Normalize(uid) != uid)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return await eligibility.SourceAsync(uid, ct) ?? throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
    }
}
