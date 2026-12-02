using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentReportMentions(IMongoContext context, OperationsAnalyticsReportService reports)
{
    internal async Task<IReadOnlyList<AgentMentionCandidate>> SearchAsync(string owner, string term, CancellationToken ct)
    {
        var filters = Builders<OperationsAnalyticsJob>.Filter;
        var visible = OperationsAnalyticsHistoryService.Owned(owner) & filters.Ne(job => job.State, OperationsAnalyticsHistoryService.DELETED_STATE)
            & filters.Ne(job => job.ReportQuery, null);
        if (term.Length > 0)
        {
            var literal = new BsonRegularExpression(Regex.Escape(term), "i");
            var match = filters.Eq(job => job.Id, term) | filters.Regex(job => job.Title, literal)
                | filters.Eq(job => job.ReportQuery!.Uid, term) | filters.AnyEq(job => job.ReportQuery!.RoomIds, term)
                | filters.ElemMatch(job => job.ReportRooms, Builders<OperationsAnalyticsRoom>.Filter.Regex(room => room.Name, literal));
            if (DateOnly.TryParseExact(term, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                match |= filters.Lte(job => job.ReportQuery!.StartDate, day) & filters.Gte(job => job.ReportQuery!.EndDate, day);
            }
            visible &= match;
        }
        var rows = await context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).Find(visible)
            .SortByDescending(job => job.CreatedAtUtc).ThenByDescending(job => job.Id).Limit(AgentRecordingReads.PAGE_SIZE)
            .Project(job => new { job.Id, job.Title, job.ReportQuery, job.CreatedAtUtc }).ToListAsync(ct);
        return rows.Select(row => new AgentMentionCandidate("report", row.Id, Label(row.Title, row.ReportQuery!), CreatedAtUtc: row.CreatedAtUtc)).ToArray();
    }

    internal async Task<string[]> BindAsync(string owner, IEnumerable<AgentMentionCandidate> mentions, CancellationToken ct)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in mentions.GroupBy(mention => mention.Id, StringComparer.Ordinal))
        {
            var job = await reports.RequireOwnedAsync(group.Key, owner, ct);
            if (job.ReportQuery is null || group.Any(mention => mention.Name != Label(job.Title, job.ReportQuery)))
            {
                throw AgentToolArguments.Invalid();
            }
            if (job.State == "Completed")
            {
                var input = await reports.ReadInputAsync(job, ct);
                sources.UnionWith(input.Sources.Select(source => source.SessionId));
            }
        }
        return [.. sources];
    }

    private static string Label(string title, OperationsAnalyticsQuery query)
    {
        var period = query.StartDate == query.EndDate ? query.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) :
            FormattableString.Invariant($"{query.StartDate:yyyy-MM-dd} – {query.EndDate:yyyy-MM-dd}");
        return string.IsNullOrWhiteSpace(title) ? period : $"{title} · {period}";
    }
}
