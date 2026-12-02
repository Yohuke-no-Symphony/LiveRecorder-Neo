using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsHistoryOptions
{
    internal static async Task<OperationsAnalyticsHistoryFilterOptionsPage> ReadAsync(IMongoCollection<OperationsAnalyticsJob> jobs,
        string ownerId, string type, string? search, int page, CancellationToken cancellationToken)
    {
        var offset = OperationsAnalyticsHistoryFilters.Offset(page);
        var reports = jobs.Aggregate(new AggregateOptions { AllowDiskUse = true }).Match(OperationsAnalyticsHistoryFilters.Visible(ownerId, type));
        var subjects = type == "room" ? Rooms(reports) : reports.Project(job => new
        {
            Key = job.ReportQuery!.Uid, Name = job.ReportUserName, job.CreatedAtUtc, ReportId = job.Id
        }).As<BsonDocument>();

        var term = search?.Trim() ?? "";
        var exactId = long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number.ToString(CultureInfo.InvariantCulture) : null;
        if (term.Length > 0)
        {
            var literal = new BsonRegularExpression(Regex.Escape(term).Replace("\0", "\\x00"), "i");
            var filters = Builders<BsonDocument>.Filter;
            var match = filters.Regex("Name", literal);
            subjects = subjects.Match(exactId is null ? match : match | filters.Eq("Key", exactId));
        }
        var latestIdentity = new BsonDocument("$top", new BsonDocument
        {
            { "sortBy", new BsonDocument { { "Named", -1 }, { "CreatedAtUtc", -1 }, { "ReportId", -1 } } },
            { "output", new BsonDocument { { "Name", "$Name" }, { "AvatarUrl", "$AvatarUrl" }, { "Named", "$Named" } } }
        });
        var group = new BsonDocument { { "_id", "$Key" }, { "Identity", latestIdentity } };

        var cleanName = new BsonDocument("$trim", new BsonDocument("input", new BsonDocument("$ifNull", new BsonArray { "$Name", "" })));
        var options = subjects.AppendStage<BsonDocument>(new BsonDocument("$set", new BsonDocument("Name", cleanName)))
            .AppendStage<BsonDocument>(new BsonDocument("$set", new BsonDocument("Named", new BsonDocument("$ne", new BsonArray { "$Name", "" }))))
            .AppendStage<BsonDocument>(new BsonDocument("$group", group));
        var sort = new BsonDocument();
        if (exactId is not null)
        {
            options = options.AppendStage<BsonDocument>(new BsonDocument("$set",
                new BsonDocument("ExactId", new BsonDocument("$eq", new BsonArray { "$_id", exactId }))));
            sort.Add("ExactId", -1);
        }
        sort.Add("Identity.Named", -1).Add("Identity.Name", 1).Add("_id", 1);
        var rows = await options.Sort(sort).Skip(offset).Limit(OperationsAnalyticsHistoryFilters.PAGE_SIZE + 1).ToListAsync(cancellationToken);
        var items = rows.Take(OperationsAnalyticsHistoryFilters.PAGE_SIZE).Select(row =>
        {
            var id = row["_id"].AsString;
            var identity = row["Identity"].AsBsonDocument;
            var name = identity["Named"].AsBoolean ? identity["Name"].AsString : null;
            var avatar = type == "user" ? "/api/audience/" + Uri.EscapeDataString(id) + "/avatar"
                : identity.GetValue("AvatarUrl", BsonNull.Value) is BsonString url ? url.Value : null;
            return new OperationsAnalyticsHistoryFilterOption(id, name, avatar);
        }).ToArray();
        return new(items, page, rows.Count > items.Length);
    }

    private static IAggregateFluent<BsonDocument> Rooms(IAggregateFluent<OperationsAnalyticsJob> reports) =>
        reports.Project(job => new
        {
            job.CreatedAtUtc, ReportId = job.Id,
            Choices = job.ReportQuery!.RoomIds.Select(id => new
            {
                Key = id, Room = job.ReportRooms.FirstOrDefault(room => room.Id == id)
            })
        }).AppendStage<BsonDocument>(new BsonDocument("$unwind", "$Choices")).Project<BsonDocument>(new BsonDocument
        {
            { "Key", "$Choices.Key" }, { "Name", "$Choices.Room.Name" }, { "AvatarUrl", "$Choices.Room.AvatarUrl" },
            { "CreatedAtUtc", 1 }, { "ReportId", 1 }
        });
}
