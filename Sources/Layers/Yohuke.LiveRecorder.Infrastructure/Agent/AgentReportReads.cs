using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Domain.Localization;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed partial class AgentReportReads(IMongoContext context, OperationsAnalyticsReportService reports,
    OperationsAnalyticsHistoryService history, OperationsAnalyticsRankingService rankings, OperationsAudienceArchiveReader archives,
    ISettingsStore settingsStore, OperationsMedalAnalyticsService medalAnalytics)
{
    internal async Task<JsonNode> ListAsync(string owner, AgentToolArguments args, DateTime asOfUtc, CancellationToken ct)
    {
        if (args.Flag("publishedOnly") || args.HasAny("roomIds", "uid", "startDate", "endDate"))
        {
            return await ListPublishedAsync(owner, args, asOfUtc, ct);
        }
        var result = await history.ListAsync(owner, args.Page(), ct, args.Text("type"), asOfUtc);
        return AgentRecordingReads.Json(new { items = result.Items.Select(item => WithLink(AgentRecordingReads.Json(item), item.Id, item.Title, item.Status, item.Query)),
            result.Page, result.PageSize, result.Total,
            nextPage = AgentToolPage.Next(result.Page, result.PageSize, result.Total), asOfUtc });
    }

    internal async Task<JsonNode> ReadAsync(string owner, AgentToolArguments args, DateTime asOfUtc, string? turnId, bool statusOnly,
        CancellationToken ct)
    {
        var id = args.Required("reportId");
        var job = await reports.RequireOwnedAsync(id, owner, ct);
        Task<bool>? createdHere = null;
        Task<bool> CreatedHere() => createdHere ??= turnId is null ? Task.FromResult(false) : WasCreatedHereAsync(owner, turnId, id, ct);
        if (job.CreatedAtUtc > asOfUtc && !await CreatedHere())
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        }
        var status = await reports.ReadAsync(id, owner, ct, allowStaleSnapshot: true);
        if (status.Report is not null)
        {
            job = await reports.RequireOwnedAsync(id, owner, ct);
        }
        var publishedInScope = !(job.FinishedAtUtc > asOfUtc) || await CreatedHere();
        if (statusOnly)
        {
            var snapshotAvailable = status.Report is not null && publishedInScope;
            var sources = snapshotAvailable ? (await reports.ReadInputAsync(job, ct)).Sources : [];
            return WithLink(AgentRecordingReads.Json(new { status.Progress, status.Stages, status.ErrorCode, snapshotAvailable,
                sourceSessionIds = sources.Select(source => source.SessionId) }), id, job.Title, status.Status, job.ReportQuery!);
        }
        var report = status.Report ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE, 409);
        if (!publishedInScope)
        {
            throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_REPORT_NOT_FOUND, 404);
        }
        var input = await reports.ReadInputAsync(job, ct);
        var section = args.Text("section") ?? "summary";
        var uid = AgentRecordingReads.Uid(args);
        if (uid is not null && section is not ("summary" or "events") || section != "users" && args.HasAny("roomId", "rankBy") ||
            section != "events" && args.HasAny("sourceId", "kind", "query", "startMs", "endMs", "cursor") || section == "events" && args.HasAny("page"))
        {
            throw AgentToolArguments.Invalid();
        }
        var page = args.Page();
        object? data = section switch
        {
            "summary" when page == 1 && uid is not null => await LookupAsync(id, owner, uid, args.Flag("includePlatformSnapshots"), ct),
            "summary" when page == 1 => report,
            "users" => await UsersAsync(id, owner, args, page, ct),
            "combinations" => await CombinationsAsync(id, owner, page, ct),
            "medals" => await MedalsAsync(id, owner, page, ct),
            "guards" => await reports.GuardsAsync(id, owner, page, ct, allowStaleSnapshot: true),
            "sources" or "events" => await ArchiveAsync(owner, input, args, section, uid, ct),
            "days" => AgentToolPage.Slice(report.Days, page),
            "rooms" => AgentToolPage.Slice(report.Rooms, page),
            "overlaps" => AgentToolPage.Slice(report.Overlaps, page),
            "revenueFlows" => AgentToolPage.Slice(report.RevenueFlows, page),
            "firstFlows" => AgentToolPage.Slice(report.FirstFlows, page),
            _ => throw AgentToolArguments.Invalid()
        };
        return WithLink(AgentRecordingReads.Json(new { input.Query.StartDate, input.Query.EndDate, input.TimeZone,
            input.Fingerprint, input.FromUtc, input.ToUtc, section, data, sourceSessionIds = input.Sources.Select(source => source.SessionId) }),
            id, job.Title, status.Status, input.Query);
    }

    private async Task<OperationsAnalyticsUserDetail?> LookupAsync(string id, string owner, string uid, bool includePlatform, CancellationToken ct)
    {
        var detail = await reports.LookupAsync(id, owner, uid, ct, true);
        return detail is null || includePlatform ? detail : detail with { GuardMemberships = [] };
    }

    private async Task<object> MedalsAsync(string id, string owner, int page, CancellationToken ct)
    {
        var insights = await medalAnalytics.ReadAsync(id, owner, ct, allowStaleSnapshot: true);
        return new { insights.AsOfUtc, insights.TotalUsers, insights.CoveredUsers, insights.StaleUsers, insights.FirstObservedAtUtc,
            insights.LastObservedAtUtc, insights.StreamerLevels, insights.HighestLevels, streamers = AgentToolPage.Slice(insights.Streamers, page) };
    }

    private async Task<object> ArchiveAsync(string owner, OperationsAnalyticsReportInput input, AgentToolArguments args,
        string section, string? uid, CancellationToken ct)
    {
        if (input.Query.Uid is { } subject && uid is not null && uid != subject)
        {
            throw AgentToolArguments.Invalid();
        }
        var rooms = input.Query.RoomIds.Distinct().ToDictionary(id => id, StringComparer.Ordinal);
        var sources = await archives.DescribeAsync(input, rooms, ct);
        var fixedSources = input.Sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
        if (section == "sources")
        {
            var rows = sources.Select(s => new { sourceId = s.Id, fixedSources[s.Id].SessionId, roomId = s.Room, s.StartedAtUtc, s.FromMs, s.ToMs }).ToArray();
            var page = args.Page();
            const int size = AgentRecordingReads.PAGE_SIZE;
            return new { items = rows.Skip((page - 1) * size).Take(size), page, pageSize = size, total = rows.Length, nextPage = AgentToolPage.Next(page, size, rows.Length),
                fixedSourceCount = fixedSources.Count, unavailableSources = fixedSources.Count - rows.Length };
        }
        var sourceId = args.Required("sourceId");
        if (!fixedSources.TryGetValue(sourceId, out var original))
        {
            throw AgentToolArguments.Invalid();
        }
        var selected = sources.FirstOrDefault(s => s.Id == sourceId) ?? throw new InfrastructureException(MessageCode.AI_SOURCE_UNAVAILABLE, 409);
        var kind = args.Text("kind") ?? "Danmu";
        var from = args.OptionalOffset("startMs") ?? selected.FromMs;
        var to = args.OptionalOffset("endMs") ?? Math.Min(selected.ToMs, from + AiAudienceArchiveQuery.MAXIMUM_WINDOW_MS);
        if (kind is not ("Danmu" or "Translation" or "SuperChat"))
        {
            throw AgentToolArguments.Invalid();
        }
        var rowsPage = await archives.ReadAsync(input, selected, new()
        {
            SourceId = sourceId, Kind = kind, FromMs = from, ToMs = to, Cursor = args.Cursor(), Search = args.Text("query"), Limit = AgentRecordingReads.PAGE_SIZE
        }, owner, input.Query.Uid ?? uid, SupportedLanguages.DEFAULT, ct, restrictSubject: true);
        if (rowsPage.Error is not null)
        {
            throw rowsPage.Error == nameof(MessageCode.REQUEST_INVALID) ? AgentToolArguments.Invalid() :
                new InfrastructureException(MessageCode.AI_SOURCE_UNAVAILABLE, 409);
        }
        return new { sourceId, original.SessionId, fromMs = from, toMs = to, rowsPage.Items, rowsPage.NextCursor, rowsPage.Revision };
    }

    private async Task<bool> WasCreatedHereAsync(string owner, string turnId, string reportId, CancellationToken ct)
    {
        var activities = await context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == turnId && t.OwnerId == owner && t.Kind == "chat")
            .Project(t => t.Activities).FirstOrDefaultAsync(ct);
        return activities?.Any(a => a.Name == "create_report" && a.State == "Completed" &&
            JsonNode.Parse(a.Output)?["reportId"]?.GetValue<string>() == reportId) == true;
    }

    private async Task<object> UsersAsync(string id, string owner, AgentToolArguments args, int page, CancellationToken ct)
    {
        var rows = await rankings.ReadAsync(id, owner, new() { Page = page, RankBy = args.Text("rankBy") ?? OperationsAnalyticsRankingQuery.REVENUE,
            RoomId = args.Text("roomId") }, ct, allowStaleSnapshot: true);
        return new { rows.Items, rows.Page, rows.PageSize, rows.Total, rows.Percentiles, rows.ValueInsights, nextPage = AgentToolPage.Next(page, rows.PageSize, rows.Total) };
    }

    private async Task<object> CombinationsAsync(string id, string owner, int page, CancellationToken ct)
    {
        var rows = await reports.CombinationsAsync(id, owner, page, ct, allowStaleSnapshot: true);
        return new { rows.Items, rows.Page, rows.PageSize, rows.Total, nextPage = AgentToolPage.Next(page, rows.PageSize, rows.Total) };
    }
}
