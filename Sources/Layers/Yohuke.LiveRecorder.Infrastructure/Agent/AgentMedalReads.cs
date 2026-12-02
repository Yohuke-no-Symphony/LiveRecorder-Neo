using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentMedalReads(AudienceMedalHistoryService history)
{
    internal async Task<JsonNode> ReadAsync(AgentToolArguments args, DateTime asOfUtc, CancellationToken ct)
    {
        var uid = AgentRecordingReads.Uid(args) ?? throw AgentToolArguments.Invalid();
        var page = args.Page();
        if (args.HasAny("beforeId", "afterId"))
        {
            if (args.HasAny("snapshotId", "fromUtc", "toUtc", "streamerUid"))
            {
                throw AgentToolArguments.Invalid();
            }
            var comparison = await history.CompareAsync(uid, args.Required("beforeId"), args.Required("afterId"), asOfUtc, ct);
            return AgentRecordingReads.Json(new { uid, asOfUtc, comparison.BeforeId, comparison.AfterId, comparison.BeforeObservedAtUtc,
                comparison.AfterObservedAtUtc, changes = AgentToolPage.Slice(comparison.Changes, page), comparison.SourceSessionIds });
        }
        if (args.HasAny("snapshotId"))
        {
            if (args.HasAny("fromUtc", "toUtc", "streamerUid"))
            {
                throw AgentToolArguments.Invalid();
            }
            var (item, source) = await history.ReadObservationAsync(uid, args.Required("snapshotId"), asOfUtc, ct);
            return AgentRecordingReads.Json(new { uid, asOfUtc, item.Id, item.ObservedAtUtc, item.Status,
                medals = AgentToolPage.Slice(item.Medals, page), changes = AgentToolPage.Slice(item.Changes, page), sourceSessionIds = new[] { source } });
        }
        var streamerUid = args.Text("streamerUid");
        var result = await history.ReadAsync(uid, page, asOfUtc, args.Utc("fromUtc"), args.Utc("toUtc"), streamerUid, ct);
        var items = result.Items.Select(item => new { item.Id, item.ObservedAtUtc, item.Status, medalCount = item.Medals.Length,
            changeCount = item.Changes.Length, matchingMedal = streamerUid is null ? null : item.Medals.FirstOrDefault(),
            matchingChanges = streamerUid is null ? null : item.Changes });
        return AgentRecordingReads.Json(new { uid, asOfUtc, items, result.Page, result.PageSize, result.Total, result.NextPage, result.SourceSessionIds });
    }
}
