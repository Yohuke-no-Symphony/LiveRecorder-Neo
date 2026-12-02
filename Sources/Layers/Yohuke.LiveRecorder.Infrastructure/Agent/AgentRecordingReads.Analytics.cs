using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed partial class AgentRecordingReads
{
    internal async Task<JsonNode> AnalyticsAsync(string owner, AgentToolArguments args, DateTime asOfUtc, CancellationToken ct, string? turnId)
    {
        var id = args.Required("sessionId");
        var detail = await archives.VisibleAsync(id, ct);
        var source = await archives.PinAsync(owner, id, asOfUtc, ct, turnId);
        var from = args.OptionalOffset("startMs") ?? 0;
        var to = args.OptionalOffset("endMs") ?? source.EndMs;
        var section = args.Text("section") ?? "summary";
        var page = args.Page();
        var rankBy = args.Text("rankBy");
        if (from > to || to > source.EndMs || rankBy is not null && section != "users" ||
            section == "summary" && page != 1 || section is not ("summary" or "users" or "minutes" or "online" or "translators" or "translations" or "hotspots" or "baselines"))
        {
            throw AgentToolArguments.Invalid();
        }
        var report = (await archives.MetricsAsync(source, from, to, ct)).Report;
        var gaps = Math.Max(report.CoverageGaps, source.Gaps.Count(gap => gap.StartMs < to && gap.EndMs > from));
        object data = section switch
        {
            "summary" => new { report.ActiveUsers, report.DanmuUsers, report.PayingUsers, report.DanmuCount, report.GiftCount,
                report.GiftQuantity, report.SuperChatCount, report.GuardCount, report.RedPocketCount, report.ObservedAmount,
                report.GoldGiftValue, report.ProtocolPaidAmount, report.QuotedAmount, report.UnknownAmountCount, report.UnknownGiftQuantity,
                report.UnidentifiedFinancialEvents, report.Categories,
                online = new { report.Online.Peak, report.Online.Average, report.Online.ObservedMs, report.Online.RangeMs, report.Online.CoverageRate },
                translations = new { report.Translations.Count, report.Translations.Users } },
            "users" => AgentToolPage.Slice(rankBy is null ? report.TopUsers : report.UserRankings.GetValueOrDefault(rankBy) ?? throw AgentToolArguments.Invalid(), page),
            "minutes" => AgentToolPage.Slice(AiMetricProjection.Project(report), page),
            "online" => AgentToolPage.Slice(report.Online.Intervals, page),
            "translators" => AgentToolPage.Slice(report.Translations.TopUsers, page),
            "translations" => AgentToolPage.Slice(report.Translations.Buckets, page),
            _ => AgentToolPage.Slice(AiHotspotSelection.Find(id, AiMetricProjection.Project(report), from, to, section == "baselines", ct), page)
        };
        return Json(new { sessionId = id, sourceId = source.Id, asOfUtc, fromMs = from, toMs = to, section,
            coverageGaps = gaps, missingArchives = source.Sources.Count(s => s.Length == 0), data,
            recordings = await DescribeAsync([detail.Session], asOfUtc, ct), sourceSessionIds = new[] { id } });
    }
}
