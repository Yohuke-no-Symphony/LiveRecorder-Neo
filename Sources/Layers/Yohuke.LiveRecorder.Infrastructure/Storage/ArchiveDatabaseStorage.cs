using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;

namespace Yohuke.LiveRecorder.Infrastructure.Storage;

internal static class ArchiveDatabaseStorage
{
    private static readonly (string Category, bool Shared, string[] Collections)[] Groups =
    [
        ("followers", false, [PlatformFollowerSnapshot.COLLECTION]),
        ("videos", false, [PlatformVideo.COLLECTION, PlatformVideoStatisticsSnapshot.COLLECTION, PlatformCommentThread.COLLECTION,
            VideoCommentVersion.COLLECTION, VideoCommentAuthorAlias.COLLECTION]),
        ("medals", true, [AudienceMedalSnapshot.COLLECTION, AudienceMedalJob.COLLECTION, "audience_medal_work"]),
        ("guards", true, [AudienceGuardSnapshot.COLLECTION, AudienceGuardMember.COLLECTION]),
        ("sessions", true, ["sessions"]),
        ("collectionJobs", true, [PlatformCollectionJob.COLLECTION, "audience_medal_clock"])
    ];

    internal static async Task<IReadOnlyList<ArchiveDatabaseUsage>> ReadAsync(IMongoDatabase database, CancellationToken ct)
    {
        var results = new List<ArchiveDatabaseUsage>(Groups.Length);
        foreach (var group in Groups)
        {
            long storage = 0;
            long indexes = 0;
            string? reason = null;
            try
            {
                foreach (var collection in group.Collections)
                {
                    var sizes = await ReadCollectionAsync(database, collection, ct);
                    storage += sizes.Storage;
                    indexes += sizes.Indexes;
                }
            }
            catch (MongoCommandException error) when (error.Code == 13)
            {
                reason = "permission";
            }
            catch (Exception error) when (error is MongoCommandException or NotSupportedException)
            {
                reason = "statistics";
            }
            catch (Exception error) when (error is MongoException or TimeoutException)
            {
                results.AddRange(Groups.Skip(results.Count).Select(remaining =>
                    new ArchiveDatabaseUsage(remaining.Category, remaining.Shared, null, null, "connection")));
                break;
            }
            results.Add(new(group.Category, group.Shared, reason is null ? storage : null, reason is null ? indexes : null, reason));
        }
        return results;
    }

    private static async Task<(long Storage, long Indexes)> ReadCollectionAsync(IMongoDatabase database, string name, CancellationToken ct)
    {
        var collection = database.GetCollection<BsonDocument>(name);
        PipelineDefinition<BsonDocument, BsonDocument> pipeline = new BsonDocument[]
        {
            new("$collStats", new BsonDocument("storageStats", new BsonDocument())),
            new("$project", new BsonDocument
            {
                { "_id", 0 }, { "storage", "$storageStats.storageSize" }, { "indexes", "$storageStats.totalIndexSize" }
            })
        };
        try
        {
            var shards = await collection.Aggregate(pipeline).ToListAsync(ct);
            long storage = 0;
            long indexes = 0;
            foreach (var shard in shards)
            {
                if (!shard.TryGetValue("storage", out var storageBytes) || !storageBytes.IsNumeric ||
                    !shard.TryGetValue("indexes", out var indexBytes) || !indexBytes.IsNumeric)
                {
                    throw new NotSupportedException();
                }
                storage += storageBytes.ToInt64();
                indexes += indexBytes.ToInt64();
            }
            return (storage, indexes);
        }
        catch (MongoCommandException error) when (error.Code == 26)
        {
            return (0, 0);
        }
    }
}
