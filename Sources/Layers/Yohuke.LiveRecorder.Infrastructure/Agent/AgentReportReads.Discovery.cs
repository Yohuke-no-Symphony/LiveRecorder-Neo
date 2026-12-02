using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed partial class AgentReportReads
{
    private static JsonNode WithLink(JsonNode result, string id, string title, string status, OperationsAnalyticsQuery query)
    {
        result["reportId"] = id;
        result["url"] = "/operations-analytics?report=" + Uri.EscapeDataString(id);
        result["title"] = string.IsNullOrWhiteSpace(title) ? query.Uid is { } uid ? "UID " + uid : string.Join(" · ", query.RoomIds) : title;
        result["status"] = status;
        return result;
    }

    internal async Task<JsonNode> CreateOrReuseAsync(string owner, string displayName, string actionId, AgentToolArguments args,
        DateTime asOfUtc, CancellationToken ct)
    {
        var query = new OperationsAnalyticsQuery
        {
            RoomIds = args.Rooms(), StartDate = args.Day("startDate"), EndDate = args.Day("endDate"), Uid = AgentRecordingReads.Uid(args)
        };
        var jobs = context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var regenerate = args.Flag("regenerate");
        if (!regenerate && !await jobs.Find(job => job.Id == actionId && job.OwnerId == owner).AnyAsync(ct))
        {
            await foreach (var (job, sources) in FindPublishedAsync(owner, args, asOfUtc, ct))
            {
                return WithLink(AgentRecordingReads.Json(new { reused = true, sourceSessionIds = sources }), job.Id, job.Title,
                    OperationsAnalyticsReportService.PublishedStatus(job.ReportCoverage), job.ReportQuery!);
            }
        }
        var created = await reports.CreateAsync(query, owner, displayName, ct, actionId);
        var approved = await reports.RequireOwnedAsync(created.Id, owner, ct);
        var ids = approved.State == "Completed" ? (await reports.ReadInputAsync(approved, ct)).Sources.Select(s => s.SessionId).Distinct().ToArray() : [];
        return WithLink(AgentRecordingReads.Json(new { reused = false, sourceSessionIds = ids }), approved.Id, approved.Title, created.Status, query);
    }

    private async Task<JsonNode> ListPublishedAsync(string owner, AgentToolArguments args, DateTime asOfUtc, CancellationToken ct)
    {
        const int size = AgentRecordingReads.PAGE_SIZE;
        var page = args.Page();
        var skip = (page - 1) * size;
        var items = new JsonArray();
        var sources = new HashSet<string>(StringComparer.Ordinal);
        int? nextPage = null;
        await foreach (var (job, ids) in FindPublishedAsync(owner, args, asOfUtc, ct))
        {
            if (skip > 0)
            {
                skip--;
                continue;
            }
            if (items.Count == size)
            {
                nextPage = page + 1;
                break;
            }
            var query = job.ReportQuery!;
            items.Add(WithLink(AgentRecordingReads.Json(new { job.Id, query, rooms = job.ReportRooms, timeZone = job.ReportTimeZone,
                job.CreatedAtUtc, job.FinishedAtUtc }), job.Id, job.Title, OperationsAnalyticsReportService.PublishedStatus(job.ReportCoverage), query));
            sources.UnionWith(ids);
        }
        return AgentRecordingReads.Json(new { items, page, pageSize = size, nextPage, asOfUtc, sourceSessionIds = sources });
    }

    private async IAsyncEnumerable<(OperationsAnalyticsJob Job, string[] Sources)> FindPublishedAsync(string owner, AgentToolArguments args,
        DateTime asOfUtc, [EnumeratorCancellation] CancellationToken ct)
    {
        var rooms = args.HasAny("roomIds") ? args.Rooms() : null;
        DateOnly? start = args.HasAny("startDate") ? args.Day("startDate") : null;
        DateOnly? end = args.HasAny("endDate") ? args.Day("endDate") : null;
        var uid = AgentRecordingReads.Uid(args);
        var type = args.Text("type");
        if (type is not (null or "room" or "user") || type == "room" && uid is not null || start > end)
        {
            throw AgentToolArguments.Invalid();
        }
        var settings = await settingsStore.GetAsync(ct);
        var f = Builders<OperationsAnalyticsJob>.Filter;
        var filter = f.Where(job => job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT && job.OwnerId == owner &&
            job.State == "Completed" && job.ReportQuery != null && job.ReportTimeZone == settings.TimeZone &&
            job.CreatedAtUtc <= asOfUtc && (job.FinishedAtUtc == null || job.FinishedAtUtc <= asOfUtc));
        if (rooms is not null)
        {
            filter &= f.All(job => job.ReportQuery!.RoomIds, rooms) & f.Size(job => job.ReportQuery!.RoomIds, rooms.Length);
        }
        if (start.HasValue)
        {
            filter &= f.Eq(job => job.ReportQuery!.StartDate, start.Value);
        }
        if (end.HasValue)
        {
            filter &= f.Eq(job => job.ReportQuery!.EndDate, end.Value);
        }
        var fullScope = rooms is not null && start.HasValue && end.HasValue;
        if (uid is not null || type == "room" || fullScope && type is null)
        {
            filter &= f.Eq(job => job.ReportQuery!.Uid, uid);
        }
        else if (type == "user")
        {
            filter &= f.Ne(job => job.ReportQuery!.Uid, null);
        }
        var scope = fullScope ? OperationsAnalyticsReportService.Normalize(new()
        {
            RoomIds = rooms!, StartDate = start!.Value, EndDate = end!.Value, Uid = uid
        }, settings.OperationsAnalyticsDefaults.Parameters) : null;
        var range = scope is null ? default : OperationsAnalyticsCalendar.RangeUtc(scope, TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone));
        using var cursor = await context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).Find(filter)
            .SortByDescending(job => job.CreatedAtUtc).ThenByDescending(job => job.Id).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var job in cursor.Current)
            {
                if (scope is not null && ((job.ReportQuery!.Parameters ?? new OperationsAnalyticsParameters()) != scope.Parameters ||
                    job.ReportFromUtc is { } from && from != range.FromUtc || job.ReportToUtc is { } to && to != range.ToUtc))
                {
                    continue;
                }
                string[] sources;
                try
                {
                    var (published, _) = await reports.RequirePublishedAsync(job.Id, owner, ct, allowStaleSnapshot: false);
                    sources = (await reports.ReadInputAsync(published, ct)).Sources.Select(s => s.SessionId).Distinct().ToArray();
                }
                catch (Exception error) when (error is InfrastructureException { StatusCode: 404 or 409 } or FileNotFoundException or DirectoryNotFoundException or JsonException)
                {
                    continue;
                }
                if (await AgentArchiveStore.AreSourcesVisibleAsync(context, sources, ct))
                {
                    yield return (job, sources);
                }
            }
        }
    }
}
