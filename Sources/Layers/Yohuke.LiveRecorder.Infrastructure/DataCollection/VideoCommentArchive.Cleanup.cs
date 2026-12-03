using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

public sealed partial class VideoCommentArchive
{
    internal async Task RebuildAfterCleanupAsync(string streamerId, CancellationToken ct)
    {
        var scope = Filter.Eq(row => row.Comment.StreamerId, streamerId);
        await Authors.DeleteManyAsync(row => row.StreamerId == streamerId, ct);
        await IndexPageAuthorsAsync(streamerId, scope, ct);
        await Versions.DeleteManyAsync(scope & Filter.Eq(row => row.Comment.IsClearedParent, true), ct);

        var missingRoots = Versions.Aggregate(new AggregateOptions { AllowDiskUse = true, BatchSize = 128 })
            .Match(scope & Filter.Ne(row => row.Comment.RootRpid, null))
            .Group(row => new { row.Comment.Bvid, row.Comment.RootRpid }, group => new
            {
                Bvid = group.Key.Bvid, Rpid = group.Key.RootRpid,
                FirstVisible = group.Min(row => row.CreatedAtUtc >= row.Comment.ObservedAtUtc ? row.CreatedAtUtc : row.Comment.ObservedAtUtc)
            }).AppendStage<BsonDocument>(new BsonDocument("$lookup", new BsonDocument
            {
                { "from", VideoCommentVersion.COLLECTION }, { "localField", "Rpid" }, { "foreignField", "Comment.Rpid" },
                { "let", new BsonDocument("bvid", "$Bvid") },
                { "pipeline", new BsonArray
                    {
                        new BsonDocument("$match", new BsonDocument
                        {
                            { "Comment.StreamerId", streamerId }, { "Comment.RootRpid", BsonNull.Value },
                            { "$expr", new BsonDocument("$eq", new BsonArray { "$Comment.Bvid", "$$bvid" }) }
                        }),
                        new BsonDocument("$limit", 1), new BsonDocument("$project", new BsonDocument("_id", 1))
                    }
                }, { "as", "roots" }
            })).Match(new BsonDocument("roots.0", new BsonDocument("$exists", false)));
        using var cursor = await missingRoots.ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            var parents = cursor.Current.Select(row =>
            {
                var bvid = row["Bvid"].AsString;
                var rpid = row["Rpid"].AsString;
                return new VideoCommentVersion
                {
                    Id = $"cleared-parent:{streamerId}:{bvid}:{rpid}", CreatedAtUtc = row["FirstVisible"].ToUniversalTime(),
                    Comment = new ArchivedVideoComment(streamerId, bvid, "", rpid, null, null, "", "", "",
                        DateTime.UnixEpoch, DateTime.UnixEpoch, null, null, IsClearedParent: true)
                };
            }).ToList();
            if (parents.Count > 0)
            {
                await Versions.InsertManyAsync(parents, cancellationToken: ct);
            }
        }
    }
}
