using System.Globalization;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

public sealed partial class PlatformArchiveService
{
    /// <summary>分页读取已发布的观众快照；显式列排序作用于整份快照，缺失值始终排在最后。</summary>
    public async Task<PlatformArchivePage<PlatformArchiveAudience>> AudienceAsync(string streamerId, string kind, string snapshotId,
        int page, DateTime asOfUtc, CancellationToken ct, string? sortBy = null, string? sortOrder = null)
    {
        EnsurePage(page);
        if (kind is not ("medals" or "guards") || !IsId(snapshotId))
        {
            throw Invalid();
        }
        var column = AudienceSortColumn(kind, sortBy, sortOrder);
        var direction = sortOrder == "desc" ? -1 : 1;
        var streamer = await StreamerAsync(streamerId, ct);
        if (kind == "guards")
        {
            var exists = await Guards.Find(GuardScope(streamer) & Builders<AudienceGuardSnapshot>.Filter.Where(item =>
                item.Id == snapshotId && item.PublishedAtUtc <= asOfUtc && item.FinishedAtUtc <= asOfUtc)).AnyAsync(ct);
            if (!exists)
            {
                throw Missing();
            }
            var scope = Builders<AudienceGuardMember>.Filter.Eq(item => item.SnapshotId, snapshotId);
            var rows = column is null
                ? await ReadPageAsync(Members, scope, Builders<AudienceGuardMember>.Sort.Ascending(item => item.Rank)
                    .Ascending(item => item.Uid), page, ct)
                : await SortedAudiencePageAsync(Members, scope, column, direction, null, page, ct);
            return Map(rows, item => new PlatformArchiveAudience(item.Uid, item.GuardLevel, item.AccompanyDays,
                UserName: item.UserName, AvatarUrl: item.AvatarUrl));
        }

        var jobs = await MedalJobsAsync(streamerId, null, null, asOfUtc, 1, [snapshotId], ct);
        if (jobs.Total != 1)
        {
            throw Missing();
        }
        var uid = streamer.Uid.ToString(CultureInfo.InvariantCulture);
        var observationsScope = MedalScope(snapshotId, asOfUtc);
        var medals = column is null
            ? await ReadPageAsync(Medals, observationsScope, Builders<AudienceMedalSnapshot>.Sort.Ascending(item => item.Id), page, ct)
            : await SortedAudiencePageAsync(Medals, observationsScope, column, direction, uid, page, ct);
        var observations = medals.Items.ToList();
        await medalStore.ResolveStatesAsync(observations, ct);
        return new(observations.Select(item => new PlatformArchiveAudience(item.Uid,
            MedalLevel: item.Medals.FirstOrDefault(medal => medal.TargetUid == uid)?.Level)).ToArray(), page,
            PAGE_SIZE, medals.Total, medals.NextPage);
    }

    private static string? AudienceSortColumn(string kind, string? sortBy, string? sortOrder)
    {
        if (sortOrder is not (null or "asc" or "desc") || sortOrder is not null && sortBy is null)
        {
            throw Invalid();
        }
        return (kind, sortBy) switch
        {
            (_, null) => null,
            ("guards", "userName") => nameof(AudienceGuardMember.UserName),
            ("guards", "guardLevel") => nameof(AudienceGuardMember.GuardLevel),
            ("guards", "accompanyDays") => nameof(AudienceGuardMember.AccompanyDays),
            ("medals", "uid") => nameof(AudienceMedalSnapshot.Uid),
            ("medals", "medalLevel") => nameof(PlatformArchiveAudience.MedalLevel),
            _ => throw Invalid()
        };
    }

    private static async Task<PlatformArchivePage<T>> SortedAudiencePageAsync<T>(IMongoCollection<T> collection,
        FilterDefinition<T> scope, string column, int direction, string? streamerUid, int page, CancellationToken ct)
    {
        var total = await collection.CountDocumentsAsync(scope, cancellationToken: ct);
        var offset = (page - 1) * PAGE_SIZE;
        if (offset >= total)
        {
            return new([], page, PAGE_SIZE, total, null);
        }

        var query = collection.Aggregate(new AggregateOptions { AllowDiskUse = true }).Match(scope).As<BsonDocument>();
        BsonValue value = "$" + column;
        if (column == nameof(PlatformArchiveAudience.MedalLevel))
        {
            query = WithMedalState(query, streamerUid!);
            var stateId = new BsonDocument("$ifNull", new BsonArray { "$SameStateAsId", BsonNull.Value });
            value = new BsonDocument("$cond", new BsonArray
            {
                new BsonDocument("$ne", new BsonArray { stateId, BsonNull.Value }),
                new BsonDocument("$first", "$_state.Level"), MedalLevel(streamerUid!)
            });
        }
        if (column == nameof(AudienceGuardMember.UserName))
        {
            value = new BsonDocument("$trim", new BsonDocument("input", new BsonDocument("$ifNull", new BsonArray { value, "" })));
        }
        query = query.AppendStage<BsonDocument>(new BsonDocument("$set", new BsonDocument
        {
            { "_value", new BsonDocument("$ifNull", new BsonArray { value, BsonNull.Value }) },
            { "_digits", new BsonDocument("$ltrim", new BsonDocument { { "input", "$Uid" }, { "chars", "0" } }) }
        }));
        var missing = column == nameof(AudienceGuardMember.UserName) ? (BsonValue)"" : BsonNull.Value;
        query = query.AppendStage<BsonDocument>(new BsonDocument("$set", new BsonDocument
        {
            { "_missing", new BsonDocument("$eq", new BsonArray { "$_value", missing }) },
            { "_length", new BsonDocument("$strLenBytes", "$_digits") }
        }));
        var order = new BsonDocument("_missing", 1);
        var uidDirection = 1;
        if (column == nameof(AudienceMedalSnapshot.Uid))
        {
            uidDirection = direction;
        }
        else
        {
            order.Add("_value", direction);
        }
        order.Add("_length", uidDirection).Add("_digits", uidDirection).Add("_id", 1);
        var items = await query.Sort(order).Skip(offset).Limit(PAGE_SIZE).AppendStage<T>(new BsonDocument("$unset",
            new BsonArray { "_value", "_missing", "_digits", "_length", "_state" })).ToListAsync(ct);
        return new(items, page, PAGE_SIZE, total, (long)offset + PAGE_SIZE < total ? page + 1 : null);
    }

    private static IAggregateFluent<BsonDocument> WithMedalState(IAggregateFluent<BsonDocument> query, string streamerUid)
    {
        return query.AppendStage<BsonDocument>(new BsonDocument("$lookup", new BsonDocument
        {
            { "from", AudienceMedalSnapshot.COLLECTION }, { "localField", nameof(AudienceMedalSnapshot.SameStateAsId) },
            { "foreignField", "_id" }, { "as", "_state" },
            { "let", new BsonDocument { { "uid", "$Uid" }, { "status", "$Status" }, { "time", "$ObservedAtUtc" } } },
            { "pipeline", new BsonArray
                {
                    new BsonDocument("$match", new BsonDocument
                    {
                        { nameof(AudienceMedalSnapshot.SameStateAsId), BsonNull.Value },
                        { "$expr", new BsonDocument("$and", new BsonArray
                            {
                                new BsonDocument("$eq", new BsonArray { "$Uid", "$$uid" }),
                                new BsonDocument("$eq", new BsonArray { "$Status", "$$status" }),
                                new BsonDocument("$lte", new BsonArray { "$ObservedAtUtc", "$$time" })
                            }) }
                    }),
                    new BsonDocument("$project", new BsonDocument { { "_id", 0 }, { "Level", MedalLevel(streamerUid) } })
                }
            }
        }));
    }

    private static BsonDocument MedalLevel(string streamerUid)
    {
        var badges = new BsonDocument("$filter", new BsonDocument
        {
            { "input", "$Medals" }, { "as", "badge" }, { "limit", 1 },
            { "cond", new BsonDocument("$eq", new BsonArray { "$$badge.TargetUid", streamerUid }) }
        });
        return new BsonDocument("$let", new BsonDocument
        {
            { "vars", new BsonDocument("badge", new BsonDocument("$first", badges)) }, { "in", "$$badge.Level" }
        });
    }
}
