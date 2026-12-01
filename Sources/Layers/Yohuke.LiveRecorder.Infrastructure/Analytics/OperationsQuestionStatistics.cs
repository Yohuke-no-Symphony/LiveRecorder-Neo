using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsQuestionStatistics(OperationsAnalyticsReportService reports, OperationsAnalyticsRankingService rankings)
{
    private const int PAGE_SIZE = 20;

    internal async Task<OperationsQuestionToolPage> ReadAsync(AiAnalysisJob job, OperationsQuestionAnalyticsQuery query,
        string evidenceId, CancellationToken cancellationToken)
    {
        if (query.Page <= 0 || (long)(query.Page - 1) * PAGE_SIZE > int.MaxValue || query.DataSet is null ||
            query.RequiredRooms is null || query.FromDate is { Length: > 10 } || query.ToDate is { Length: > 10 } ||
            query.Room is { Length: > 32 } || query.RequiredRooms.Any(value => value is not { Length: > 0 and <= 32 }))
        {
            return Invalid();
        }
        if (query.DataSet != "multiRoomShares" && (query.RequiredRooms.Count > 0 || query.MinRooms.HasValue || query.MaxRooms.HasValue ||
                query.MinRevenue.HasValue || query.MinInteractions.HasValue) ||
            query.DataSet != "days" && (query.FromDate is not null || query.ToDate is not null) ||
            query.Room is not null && query.DataSet is not ("rooms" or "userActivity"))
        {
            return Invalid();
        }
        var (reportJob, report) = await reports.RequirePublishedAsync(job.OperationsReportId!, job.OwnerId, cancellationToken, allowStaleSnapshot: true);
        var labels = report.Query.RoomIds.Select((id, index) => (Id: id, Label: OperationsQuestionService.RoomToken(index + 1)))
            .ToDictionary(item => item.Id, item => item.Label, StringComparer.Ordinal);
        var roomId = ResolveRoom(query.Room, labels);
        if (query.Room is not null && roomId is null)
        {
            return Invalid();
        }
        var offset = checked((query.Page - 1) * PAGE_SIZE);
        object? data;
        int? next = null;
        switch (query.DataSet)
        {
            case "summary" when query.Page == 1:
                data = new
                {
                    Scope = report.Query.Uid is null ? "Group" : "User", report.Query.StartDate, report.Query.EndDate,
                    report.FromUtc, report.ToUtc, report.TimeZone, report.Coverage, report.Totals,
                    OperatingDayStartMinute = report.Query.Parameters?.OperatingDayStartMinute,
                    CrossRoomWindowMinutes = report.Query.Parameters?.CrossRoomWindowMinutes,
                    ContinuousGapMinutes = report.Query.Parameters?.ContinuousGapMinutes,
                    RevisitDays = report.Query.Parameters?.RevisitDays,
                    SelectedRooms = labels.Count, report.InteractionsByHour
                };
                break;
            case "rooms":
                var rooms = report.Rooms.Where(room => (roomId is null || room.RoomId == roomId) && labels.ContainsKey(room.RoomId)).ToArray();
                data = new { Total = rooms.Length, Rooms = rooms.Skip(offset).Take(PAGE_SIZE).Select(room =>
                    new { Room = labels[room.RoomId], room.Metrics, room.ExclusiveUsers }).ToArray() };
                next = Next(query.Page, offset, rooms.Length);
                break;
            case "days":
                if (!ReadDate(query.FromDate, report.Query.StartDate, out var from) || !ReadDate(query.ToDate, report.Query.EndDate, out var to) ||
                    from < report.Query.StartDate || to > report.Query.EndDate || from > to)
                {
                    return Invalid();
                }
                var days = report.Days.Where(day => day.Date >= from && day.Date <= to).ToArray();
                data = new { FromDate = from, ToDate = to, report.TimeZone, report.Coverage, Total = days.Length,
                    Days = days.Skip(offset).Take(PAGE_SIZE).ToArray() };
                next = Next(query.Page, offset, days.Length);
                break;
            case "combinations" when report.Query.Uid is null:
                var combinations = await reports.CombinationsAsync(report.ReportId, job.OwnerId, query.Page, cancellationToken, allowStaleSnapshot: true);
                data = new { combinations.Total, combinations.Page, combinations.PageSize,
                    Groups = combinations.Items.Select(group => new
                    {
                        Rooms = group.RoomIds.Where(labels.ContainsKey).Select(id => labels[id]).ToArray(), group.Users, group.ObservedAmount
                    }).ToArray() };
                next = (long)combinations.Page * combinations.PageSize < combinations.Total ? query.Page + 1 : null;
                break;
            case "multiRoomShares" when report.Query.Uid is null:
                var required = query.RequiredRooms.Select(value => ResolveRoom(value, labels)).ToArray();
                if (required.Any(value => value is null))
                {
                    return Invalid();
                }
                var matches = await rankings.ReadMultiRoomSharesAsync(report.ReportId, job.OwnerId, new()
                {
                    RequiredRoomIds = required.OfType<string>().ToArray(), MinRooms = query.MinRooms ?? 2,
                    MaxRooms = query.MaxRooms, MinRevenue = query.MinRevenue, MinInteractions = query.MinInteractions
                }, cancellationToken, allowStaleSnapshot: true);
                data = new { matches.MatchingUsers, matches.ObservedAmount,
                    Rooms = matches.Rooms.Where(room => labels.ContainsKey(room.RoomId)).Skip(offset).Take(PAGE_SIZE).Select(room => new
                    {
                        Room = labels[room.RoomId], room.Users, room.UserShare, room.ObservedAmount, room.RevenueShare
                    }).ToArray() };
                next = Next(query.Page, offset, matches.Rooms.Length);
                break;
            case "userActivity" when report.Query.Uid is { } uid:
                var detail = (await reports.ReadUserAsync(reportJob, uid, cancellationToken))?.Detail;
                var localRooms = (detail?.Rooms ?? []).Where(room => (roomId is null || room.RoomId == roomId) && labels.ContainsKey(room.RoomId)).ToArray();
                data = new { Activity = detail?.Activity, FirstInteractionAtUtc = detail?.FirstInteractionAtUtc,
                    FirstRevenueAtUtc = detail?.FirstRevenueAtUtc, ObservedRooms = localRooms.Length,
                    Rooms = localRooms.Skip(offset).Take(PAGE_SIZE).Select(room => new
                    {
                        Room = labels[room.RoomId], room.Metrics, room.FirstInteractionAtUtc, room.FirstRevenueAtUtc, room.InteractionsByHour
                    }).ToArray() };
                next = Next(query.Page, offset, localRooms.Length);
                break;
            default:
                return Invalid();
        }

        var result = JsonSerializer.SerializeToNode(data, JsonFiles.Options);
        return new()
        {
            Data = result, NextPage = next,
            Evidence = new() { Id = evidenceId, Kind = "Metrics", Label = DatasetLabel(query.DataSet, job.OperationsQuestion!.Language),
                Text = result!.ToJsonString(JsonFiles.Options) }
        };
    }

    private static string DatasetLabel(string dataSet, string language) => (dataSet, language) switch
    {
        ("rooms", "en-US") => "Room statistics",
        ("days", "en-US") => "Operating-day statistics",
        ("combinations", "en-US") => "Room combinations",
        ("multiRoomShares", "en-US") => "Multi-room audience shares",
        ("userActivity", "en-US") => "User activity",
        (_, "en-US") => "Report summary",
        ("rooms", "ja-JP") => "ルーム別統計",
        ("days", "ja-JP") => "運営日別統計",
        ("combinations", "ja-JP") => "ルームの組み合わせ",
        ("multiRoomShares", "ja-JP") => "複数ルーム視聴者の割合",
        ("userActivity", "ja-JP") => "ユーザーの活動",
        (_, "ja-JP") => "レポート概要",
        ("rooms", _) => "直播间统计",
        ("days", _) => "运营日统计",
        ("combinations", _) => "直播间组合",
        ("multiRoomShares", _) => "多房观众占比",
        ("userActivity", _) => "用户活跃度",
        _ => "报表总览"
    };

    private static string? ResolveRoom(string? value, IReadOnlyDictionary<string, string> labels)
    {
        if (value is null)
        {
            return null;
        }
        var index = 0;
        foreach (var (id, label) in labels)
        {
            var position = (++index).ToString(CultureInfo.InvariantCulture);
            if (value == label || value == "直播间 " + position || value == "Room " + position || value == "ルーム " + position)
            {
                return id;
            }
        }
        return null;
    }

    private static bool ReadDate(string? value, DateOnly fallback, out DateOnly date)
    {
        date = fallback;
        return value is null || DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static int? Next(int page, int offset, int length) => (long)offset + PAGE_SIZE < length ? page + 1 : null;

    private static OperationsQuestionToolPage Invalid() => new() { Error = nameof(MessageCode.REQUEST_INVALID) };
}
