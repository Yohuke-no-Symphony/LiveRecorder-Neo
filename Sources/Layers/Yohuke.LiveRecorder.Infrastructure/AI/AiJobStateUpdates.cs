using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

internal static class AiJobStateUpdates
{
    private static FilterDefinitionBuilder<AiAnalysisJob> Filters => Builders<AiAnalysisJob>.Filter;

    internal static FilterDefinition<AiAnalysisJob> LeaseIdentity(AiAnalysisJob job) => Filters.Eq(value => value.Id, job.Id)
        & Filters.Eq(value => value.WorkerId, job.WorkerId) & Filters.Eq(value => value.Attempt, job.Attempt)
        & Filters.Eq(value => value.LeaseTokenHash, job.LeaseTokenHash);

    internal static FilterDefinition<AiAnalysisJob> AtRevision(AiAnalysisJob job)
    {
        var revision = Filters.Eq(value => value.ExecutionRevision, job.ExecutionRevision);
        if (job.ExecutionRevision == 0)
        {
            revision |= Filters.Exists(value => value.ExecutionRevision, false);
        }
        return revision;
    }

    internal static FilterDefinition<AiAnalysisJob> Current(AiAnalysisJob job)
    {
        var cancelled = job.CancelRequested ? Filters.Eq(value => value.CancelRequested, true) : Filters.Ne(value => value.CancelRequested, true);
        var publication = job.PublicationStarted ? Filters.Eq(value => value.PublicationStarted, true) : Filters.Ne(value => value.PublicationStarted, true);
        return LeaseIdentity(job) & AtRevision(job) & Filters.Eq(value => value.State, job.State) & cancelled & publication;
    }

    internal static FilterDefinition<AiAnalysisJob> Expired(DateTime cutoff) =>
        Filters.Eq(value => value.LeaseUntilUtc, null) | Filters.Lte(value => value.LeaseUntilUtc, cutoff);

    internal static FilterDefinition<AiAnalysisJob> ValidLease =>
        new BsonDocument("$expr", new BsonDocument("$gt", new BsonArray { "$" + nameof(AiAnalysisJob.LeaseUntilUtc), "$$NOW" }));

    internal static UpdateDefinition<AiAnalysisJob> Advance(UpdateDefinition<AiAnalysisJob> update) =>
        update.Inc(value => value.ExecutionRevision, 1);

    internal static Task RequestCancellationAsync(IMongoCollection<AiAnalysisJob> jobs, FilterDefinition<AiAnalysisJob> scope,
        DateTime now, CancellationToken cancellationToken)
    {
        var active = Filters.In(value => value.State, new[] { "Queued", "Running" }) & Filters.Ne(value => value.PublicationStarted, true);
        var queued = new BsonDocument("$eq", new BsonArray { "$" + nameof(AiAnalysisJob.State), "Queued" });
        var revision = new BsonDocument("$ifNull", new BsonArray { "$" + nameof(AiAnalysisJob.ExecutionRevision), 0L });
        var update = new PipelineUpdateDefinition<AiAnalysisJob>(new[]
        {
            new BsonDocument("$set", new BsonDocument
            {
                { nameof(AiAnalysisJob.CancelRequested), true },
                { nameof(AiAnalysisJob.ExecutionRevision), new BsonDocument("$add", new BsonArray { revision, 1L }) },
                { nameof(AiAnalysisJob.State), IfQueued(queued, nameof(AiAnalysisJob.State), "Cancelled") },
                { nameof(AiAnalysisJob.ActiveKey), IfQueued(queued, nameof(AiAnalysisJob.ActiveKey), BsonNull.Value) },
                { nameof(AiAnalysisJob.ErrorCode), IfQueued(queued, nameof(AiAnalysisJob.ErrorCode), "AI_CANCELLED") },
                { nameof(AiAnalysisJob.FinishedAtUtc), IfQueued(queued, nameof(AiAnalysisJob.FinishedAtUtc), new BsonDateTime(now)) },
                { nameof(AiAnalysisJob.LastProgressAtUtc), IfQueued(queued, nameof(AiAnalysisJob.LastProgressAtUtc), new BsonDateTime(now)) }
            })
        });
        return jobs.UpdateManyAsync(scope & active & (Filters.Ne(value => value.CancelRequested, true) | Filters.Eq(value => value.State, "Queued")),
            update, cancellationToken: cancellationToken);
    }

    private static BsonDocument IfQueued(BsonDocument queued, string field, BsonValue value) =>
        new("$cond", new BsonArray { queued, value, "$" + field });
}
