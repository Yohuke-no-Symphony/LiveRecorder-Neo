using MongoDB.Bson;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Tasks;

internal static partial class TaskHistoryProjection
{
    internal static List<BsonDocument> VideoBatchStatus(string directoryId)
    {
        var pipeline = ById(PlatformCollection(), directoryId);
        pipeline.Add(new("$project", new BsonDocument
        {
            { "_id", 0 }, { "State", 1 }, { "FinishedAtUtc", 1 }, { "Error", "$Data.Error" },
            { "ObservedAtUtc", "$Data.ObservedAtUtc" }, { "DueAtUtc", "$Data.DueAtUtc" }
        }));
        return pipeline;
    }

    private static List<BsonDocument> PlatformCollection()
    {
        var videos = And(Eq("$Kind", "VideoDirectory"), Eq("$State", "Completed"), Eq("$DirectoryComplete", true));
        BsonValue selectedBatch = IfNull("$StatisticsBatchId", IfNull("$LastStatisticsBatchId", BsonNull.Value));
        var scheduling = Or(Ne(IfNull("$StatisticsBatchId", BsonNull.Value), BsonNull.Value), And(
            Ne(IfNull("$PublishedAtUtc", BsonNull.Value), BsonNull.Value), Eq(selectedBatch, BsonNull.Value),
            Eq(IfNull("$AutomaticStatisticsSkipped", false), false),
            Eq(IfNull("$StatisticsScheduledAtUtc", BsonNull.Value), BsonNull.Value)));
        var cancelledDispatch = Ne(IfNull("$StatisticsDispatchCancelledAtUtc", BsonNull.Value), BsonNull.Value);
        var pendingDispatch = And(videos, Gt(IfNull("$ItemCount", 0), 0), scheduling, Eq(cancelledDispatch, false),
            Ne(IfNull("$ArchiveDataPurged", false), true));
        var undispatched = Maximum(0, new BsonDocument("$subtract", new BsonArray { IfNull("$ItemCount", 0), "$_statistics.Total" }));
        var queued = Cond(pendingDispatch, undispatched, 0);
        var cancelled = Cond(cancelledDispatch, undispatched, 0);
        var cancelledCount = AddNumbers("$_statistics.Cancelled", cancelled);
        var statisticsEnd = Maximum("$_statistics.FinishedAtUtc", "$StatisticsDispatchCancelledAtUtc");
        var stats = new BsonDocument
        {
            { "Total", AddNumbers("$_statistics.Total", queued, cancelled) },
            { "Queued", AddNumbers("$_statistics.Queued", queued) },
            { "Running", "$_statistics.Running" }, { "Completed", "$_statistics.Completed" }, { "Failed", "$_statistics.Failed" },
            { "Cancelled", cancelledCount }, { "Skipped", "$_statistics.Skipped" }, { "StartedAtUtc", "$_statistics.StartedAtUtc" },
            { "FinishedAtUtc", statisticsEnd }, { "LastUpdatedAtUtc", Maximum("$_statistics.LastUpdatedAtUtc", "$StatisticsDispatchCancelledAtUtc") },
            { "Error", "$_statistics.Error" }, { "WaitReason", "$_statistics.WaitReason" }
        };
        var data = new BsonDocument
        {
            { "CollectionJob", Fields("_id", "Kind", "State", "CreatedAtUtc", "FinishedAtUtc", "ObservedAtUtc", "RequestStartedAtUtc",
                "PublishingStartedAtUtc", "PublishedAtUtc", "CollectionStartedAtUtc", "WorkerId", "Page", "Attempts", "TotalCount", "ItemCount", "IsActive",
                "CollectVideoComments", "DirectoryComplete", "ArchiveDataPurged", "StatisticsScheduledAtUtc", "StatisticsBatchId", "LastStatisticsBatchId",
                "StatisticsDispatchCancelledAtUtc", "AutomaticStatisticsSkipped", "Error") },
            { "Statistics", Cond(videos, stats, BsonNull.Value) },
            { "Comments", "$_comments" }, { "Replies", "$_replies" },
            { "Error", IfNull("$Error", IfNull("$_statistics.Error", IfNull("$_comments.Error", "$_replies.Error"))) },
            { "ObservedAtUtc", Maximum("$ObservedAtUtc", "$_statistics.ObservedAtUtc", "$_comments.ObservedAtUtc", "$_replies.ObservedAtUtc") },
            { "DueAtUtc", new BsonDocument("$min", new BsonArray { "$_statistics.DueAtUtc", "$_comments.DueAtUtc", "$_replies.DueAtUtc" }) },
            { "LastUpdatedAtUtc", Maximum("$_statistics.LastUpdatedAtUtc", "$_comments.LastUpdatedAtUtc", "$_replies.LastUpdatedAtUtc", "$StatisticsDispatchCancelledAtUtc",
                "$FinishedAtUtc", "$ObservedAtUtc", "$RequestStartedAtUtc", "$CreatedAtUtc") }
        };
        return
        [
            new("$match", new BsonDocument("Kind", new BsonDocument("$in", new BsonArray { "Followers", "VideoDirectory" }))),
            Lookup("streamers", "StreamerId", "_source", new("Name", 1)),
            VideoChildLookup(videos, selectedBatch, "VideoStatistics", "_statistics"),
            VideoChildLookup(videos, selectedBatch, "VideoComments", "_comments"),
            VideoChildLookup(videos, selectedBatch, "VideoReplies", "_replies"),
            new("$set", new BsonDocument { { "_comments", First("$_comments") }, { "_replies", First("$_replies") } }),
            new("$set", new BsonDocument("_statistics", IfNull(First("$_statistics"), new BsonDocument
                { { "Total", 0 }, { "Queued", 0 }, { "Running", 0 }, { "Completed", 0 }, { "Failed", 0 }, { "Cancelled", 0 }, { "Skipped", 0 } }))),
            Project("platformCollection", Cond(Eq("$Kind", "Followers"), "CollectFollowers", "CollectVideos"),
                IfNull(First("$_source.Name"), "$StreamerId"), BsonNull.Value, UserOrigin(), Initiator(), IfNull("$Provenance.InitiatorName", ""),
                IfNull("$_statistics.WorkerId", IfNull("$_comments.WorkerId", IfNull("$_replies.WorkerId", "$WorkerId"))), Cond(videos, VideoState(pendingDispatch, cancelledCount), NormalizedCollectionState()), data,
                finishedAt: Maximum(statisticsEnd, "$_comments.FinishedAtUtc", "$_replies.FinishedAtUtc", "$FinishedAtUtc", "$PublishedAtUtc"), attempt: "$Attempts")
        ];
    }

    private static BsonDocument VideoChildLookup(BsonValue videos, BsonValue selectedBatch, string kind, string field)
    {
        var legacyId = new BsonDocument("$split", new BsonArray { "$_id", ":" });
        var legacyBatch = Cond(Gt(new BsonDocument("$size", legacyId), 1), new BsonDocument("$arrayElemAt", new BsonArray { legacyId, 0 }), "$CreatedAtUtc");
        var active = Eq(IfNull("$IsActive", true), true);
        var failed = In("$State", "Failed", "Unavailable");
        var queued = And(active, In("$State", "Queued", "WaitingForAccount"));
        var reason = Cond(Eq("$State", "WaitingForAccount"), "AccountUnavailable", IfNull("$Error", BsonNull.Value));
        var waitPriority = Cond(queued, Cond(Eq(reason, BsonNull.Value), 3,
            Cond(In(reason, "RequestInterval", "RateLimited", "PlatformCooldown"), 2, 1)), 0);
        var ranking = new BsonDocument { { "_workerRank", Cond(Ne(IfNull("$WorkerId", BsonNull.Value), BsonNull.Value),
            Cond(And(active, Eq("$State", "Running")), 2, 1), 0) },
            { "_waitRank", waitPriority },
            { "_failureRank", Cond(And(failed, Ne(IfNull("$Error", BsonNull.Value), BsonNull.Value)), 1, 0) },
            { "_lastUpdate", Maximum("$FinishedAtUtc", "$PublishedAtUtc", "$ObservedAtUtc", "$RequestStartedAtUtc", "$CreatedAtUtc") } };
        var group = new BsonDocument
        {
            { "_id", "$_batch" }, { "CreatedAtUtc", new BsonDocument("$max", "$CreatedAtUtc") },
            { "CompletedPages", new BsonDocument("$sum", "$CompletedPages") }, { "CollectedComments", new BsonDocument("$sum", "$ItemCount") },
            { "Total", new BsonDocument("$sum", 1) }, { "Queued", SumWhen(queued) },
            { "Running", SumWhen(And(active, Eq("$State", "Running"))) }, { "Completed", SumWhen(Eq("$State", "Completed")) },
            { "Failed", SumWhen(failed) }, { "Cancelled", SumWhen(Eq("$State", "Cancelled")) }, { "Skipped", SumWhen(Eq("$State", "Skipped")) },
            { "StartedAtUtc", new BsonDocument("$min", "$CollectionStartedAtUtc") },
            { "ObservedAtUtc", new BsonDocument("$max", "$ObservedAtUtc") },
            { "DueAtUtc", new BsonDocument("$min", Cond(active, "$DueAtUtc", BsonNull.Value)) },
            { "FinishedAtUtc", new BsonDocument("$max", "$FinishedAtUtc") }, { "LastUpdatedAtUtc", new BsonDocument("$max", "$_lastUpdate") },
            { "WaitReason", Top("_waitRank", Cond(queued, reason, BsonNull.Value)) },
            { "WorkerId", Top("_workerRank", "$WorkerId") }, { "Error", Top("_failureRank", Cond(failed, "$Error", BsonNull.Value)) }
        };
        return new("$lookup", new BsonDocument
        {
            { "from", PlatformCollectionJob.COLLECTION },
            { "let", new BsonDocument { { "parent", Cond(videos, "$_id", BsonNull.Value) }, { "selectedBatch", selectedBatch } } },
            { "pipeline", new BsonArray
            {
                new BsonDocument("$match", new BsonDocument
                {
                    { "Kind", kind }, { "$expr", And(Ne("$$parent", BsonNull.Value), Eq("$DirectoryJobId", "$$parent")) }
                }),
                new BsonDocument("$set", new BsonDocument("_batch", IfNull("$StatisticsBatchId", legacyBatch))),
                new BsonDocument("$match", new BsonDocument("$expr", Or(Eq("$$selectedBatch", BsonNull.Value), Eq("$_batch", "$$selectedBatch")))),
                new BsonDocument("$set", ranking), new BsonDocument("$group", group),
                new BsonDocument("$sort", new BsonDocument { { "CreatedAtUtc", -1 }, { "_id", -1 } }), new BsonDocument("$limit", 1)
            } },
            { "as", field }
        });
    }

    private static BsonDocument VideoState(BsonValue pendingDispatch, BsonValue cancelledCount)
    {
        static BsonValue Count(string key) => AddNumbers(IfNull("$_statistics." + key, 0),
            IfNull("$_comments." + key, 0), IfNull("$_replies." + key, 0));
        var outstanding = Or(pendingDispatch, Gt(Count("Queued"), 0), Gt(Count("Running"), 0));
        var completed = Gt(Count("Completed"), 0);
        var failed = Gt(Count("Failed"), 0);
        var started = Or(Gt(Count("Running"), 0), completed, failed, Ne(IfNull(Maximum("$_statistics.StartedAtUtc",
            "$_comments.StartedAtUtc", "$_replies.StartedAtUtc"), BsonNull.Value), BsonNull.Value));
        var hasErrors = Or(failed, Gt(cancelledCount, 0), Gt(Count("Cancelled"), 0));
        return Cond(outstanding, Cond(started, "Running", "Queued"), Cond(hasErrors,
            Cond(completed, "Partial", Cond(failed, "Failed", "Cancelled")), "Completed"));
    }

    private static List<BsonDocument> GuardCollection() =>
    [
        Lookup("streamers", "StreamerId", "_source", new("Name", 1)),
        Lookup("audience_guard_work", "_id", "_work", new BsonDocument
        {
            { "NextPage", 1 }, { "TotalPages", 1 }, { "WorkerId", 1 }, { "CompletedWorkerId", 1 }, { "Attempts", 1 }
        }),
        Project("platformCollection", Literal("CollectGuards"), IfNull(First("$_source.Name"), "$StreamerId"), BsonNull.Value,
            UserOrigin(), Initiator(), IfNull("$Provenance.InitiatorName", ""), IfNull(First("$_work.WorkerId"), First("$_work.CompletedWorkerId")),
            Cond(Eq("$State", "Published"), "Completed", NormalizedCollectionState()), new BsonDocument
            {
                { "GuardSnapshot", Fields("_id", "CreatedAtUtc", "State", "ObservedAtUtc", "CollectionStartedAtUtc", "PublishingStartedAtUtc",
                    "FinishedAtUtc", "PublishedAtUtc", "MemberCount", "ExpectedCount", "CompletedPages", "TotalPages", "CollectionWaitReason", "Error", "IsActive") },
                { "GuardNextPage", First("$_work.NextPage") }, { "GuardTotalPages", First("$_work.TotalPages") },
                { "LastUpdatedAtUtc", Maximum("$FinishedAtUtc", "$PublishingStartedAtUtc", "$CollectionStartedAtUtc", "$ObservedAtUtc", "$CreatedAtUtc") },
                { "Error", "$Error" }
            }, finishedAt: Maximum("$FinishedAtUtc", "$PublishedAtUtc"), attempt: First("$_work.Attempts"))
    ];

    private static BsonDocument NormalizedCollectionState()
    {
        var claimed = Ne(IfNull("$CollectionStartedAtUtc", IfNull("$RequestStartedAtUtc", BsonNull.Value)), BsonNull.Value);
        var automatic = Or(Eq(IfNull("$Error", BsonNull.Value), BsonNull.Value),
            In("$Error", "RequestInterval", "RateLimited", "PlatformCooldown"));
        return Cond(And(Eq("$State", "Queued"), claimed, automatic), "Running",
            Cond(Eq("$State", "WaitingForAccount"), "Queued", Cond(Eq("$State", "Unavailable"), "Failed", "$State")));
    }

    private static BsonDocument Fields(params string[] names) => new(names.Select(name => new BsonElement(name, "$" + name)));
    private static BsonDocument In(BsonValue value, params string[] options) => new("$in", new BsonArray { value, new BsonArray(options) });
    private static BsonDocument Gt(BsonValue first, BsonValue second) => new("$gt", new BsonArray { first, second });
    private static BsonDocument Ne(BsonValue first, BsonValue second) => new("$ne", new BsonArray { first, second });
    private static BsonDocument Maximum(params BsonValue[] values) => new("$max", new BsonArray(values));
    private static BsonDocument AddNumbers(params BsonValue[] values) => new("$add", new BsonArray(values));
    private static BsonDocument SumWhen(BsonValue condition) => new("$sum", Cond(condition, 1, 0));
    private static BsonDocument Top(string rank, BsonValue output) => new("$top", new BsonDocument
    {
        { "sortBy", new BsonDocument { { rank, -1 }, { "_lastUpdate", -1 }, { "_id", -1 } } }, { "output", output }
    });
}
