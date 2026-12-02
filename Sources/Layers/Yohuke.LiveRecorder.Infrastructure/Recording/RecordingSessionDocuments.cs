using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Recording;

internal static class RecordingSessionDocuments
{
    internal static Task ReplaceAsync(IMongoContext context, BroadcastSession session, CancellationToken ct,
        bool newlyCompleted = false)
    {
        const string FIELD = nameof(BroadcastSession.PendingMedalCollectionAtUtc);
        var pending = new BsonDocument("$ifNull", new BsonArray { "$" + FIELD, BsonNull.Value });
        if (session.State == "Completed" && session.PendingMedalCollectionAtUtc is { } recorded)
        {
            // A manifest can recover the first completion after a crash. An existing completed row
            // owns its current queue state, including an acknowledgement written concurrently.
            var firstCompletion = newlyCompleted
                ? new BsonDocument("$ne", new BsonArray { "$State", "Completed" })
                : new BsonDocument("$in", new BsonArray { "$State", new BsonArray { "Recording", "Waiting", "Finalizing" } });
            pending = new BsonDocument("$cond", new BsonArray { firstCompletion, new BsonDateTime(recorded), pending });
        }
        var replacement = new BsonDocument("$mergeObjects", new BsonArray
        {
            new BsonDocument("$literal", session.ToBsonDocument()), new BsonDocument(FIELD, pending)
        });
        PipelineDefinition<BroadcastSession, BroadcastSession> pipeline = new[] { new BsonDocument("$replaceWith", replacement) };
        return context.Collection<BroadcastSession>("sessions").UpdateOneAsync(row => row.Id == session.Id,
            Builders<BroadcastSession>.Update.Pipeline(pipeline), new UpdateOptions { IsUpsert = true }, ct);
    }
}
