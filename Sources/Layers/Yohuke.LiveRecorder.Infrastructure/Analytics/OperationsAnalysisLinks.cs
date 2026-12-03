using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Library;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>在直播档案与运营报告的既有范围之间提供跳转。</summary>
public sealed class OperationsAnalysisLinks
{
    private const int PAGE_SIZE = 30;
    private readonly OperationsAnalyticsReportService reports;
    private readonly OperationsAudienceArchiveReader reportArchives;
    private readonly SessionArchiveService liveArchives;
    private readonly ISettingsStore settings;

    internal OperationsAnalysisLinks(OperationsAnalyticsReportService reports, OperationsAudienceArchiveReader reportArchives,
        SessionArchiveService liveArchives, ISettingsStore settings)
    {
        this.reports = reports;
        this.reportArchives = reportArchives;
        this.liveArchives = liveArchives;
        this.settings = settings;
    }

    /// <summary>以网站运营日定义换算完整场次的日期预填范围。</summary>
    public async Task<OperationsAnalyticsQuery> SessionScopeAsync(string sessionId, CancellationToken ct)
    {
        var session = await liveArchives.GetAsync(sessionId, ct);
        if (session.EndedAtUtc is not { } end || session.RoomId <= 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var configuration = await settings.GetAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(configuration.TimeZone);
        var parameters = configuration.OperationsAnalyticsDefaults.Parameters;
        var last = end > session.StartedAtUtc ? end.AddTicks(-1) : session.StartedAtUtc;
        return new()
        {
            RoomIds = [session.RoomId.ToString(CultureInfo.InvariantCulture)],
            StartDate = OperationsAnalyticsCalendar.GetOperatingDate(session.StartedAtUtc, zone, parameters.OperatingDayStartMinute),
            EndDate = OperationsAnalyticsCalendar.GetOperatingDate(last, zone, parameters.OperatingDayStartMinute),
            Parameters = parameters
        };
    }

    /// <summary>从归属校验后的报表快照读取当前仍可复盘的冻结来源。</summary>
    public async Task<OperationsAnalysisSourcePage> SourcesAsync(string reportId, string ownerId, int page, bool snapshot, CancellationToken ct)
    {
        if (page is < 1 or > int.MaxValue / PAGE_SIZE)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var (job, _) = await reports.RequirePublishedAsync(reportId, ownerId, ct, snapshot);
        var input = await reports.ReadInputAsync(job, ct);
        var rooms = input.Query.RoomIds.Distinct().ToDictionary(id => id, StringComparer.Ordinal);
        var visible = await reportArchives.DescribeAsync(input, rooms, ct);
        var fixedSources = input.Sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
        var offset = (page - 1) * PAGE_SIZE;
        var items = visible.Skip(offset).Take(PAGE_SIZE).Select(source => new OperationsAnalysisSource(
            fixedSources[source.Id].SessionId, source.Room, source.StartedAtUtc, source.FromMs, source.ToMs)).ToArray();
        return new(items, page, PAGE_SIZE, visible.Count, offset + PAGE_SIZE < visible.Count ? page + 1 : null);
    }
}
