using System.Globalization;
using System.Text.Json;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsAiEvidenceMetrics
{
    private const int ROOM_LIMIT = 12;
    private const int COMBINATION_LIMIT = 8;

    internal static IReadOnlyDictionary<string, string> RoomAliases(OperationsAnalyticsReport report, string language)
    {
        var prefix = language switch
        {
            "en-US" => "Room ",
            "ja-JP" => "ルーム ",
            _ => "直播间 "
        };
        return report.Query.RoomIds.Select((roomId, index) => (RoomId: roomId, Alias: prefix + (index + 1).ToString(CultureInfo.InvariantCulture)))
            .ToDictionary(room => room.RoomId, room => room.Alias, StringComparer.Ordinal);
    }

    internal static List<AiAudienceEvidence> Build(OperationsAnalyticsReport report, OperationsAnalyticsUserDetail? user,
        OperationsAnalyticsCombination[] combinations, IReadOnlyDictionary<string, string> aliases, string language)
    {
        var labels = Labels(language);
        var metrics = user?.Metrics ?? report.Totals;
        var evidence = new List<AiAudienceEvidence>
        {
            Item("m1", labels.Scope, new
            {
                report.Query.StartDate, report.Query.EndDate, report.TimeZone, report.Coverage,
                SelectedRoomCount = report.Query.RoomIds.Count,
                metrics.InteractionUsers, metrics.PayingUsers,
                PayingParticipationDenominator = metrics.InteractionUsers,
                ExclusiveUsers = user is null ? report.ExclusiveUsers : (long?)null
            }),
            Item("m2", labels.Rooms, RoomMetrics(report, user, aliases)),
            Item("m3", labels.Times, new
            {
                InteractionsByLocalHour = HourCounts(user?.InteractionsByHour ?? report.InteractionsByHour),
                MostActiveDates = user is null ? report.Days.OrderByDescending(day => day.Metrics.InteractionUsers)
                    .ThenBy(day => day.Date).Take(7).Select(day => new { day.Date, day.Metrics.InteractionUsers }).ToArray() : null
            }),
            Item("m4", labels.Contributions, new
            {
                metrics.ObservedAmount, metrics.SuperChatAmount, metrics.GiftAmount, metrics.GuardAmount, metrics.QuotedAmount,
                metrics.UnknownAmountCount, metrics.KnownRedPocketAmount, metrics.UnknownRedPocketAmountCount, metrics.SuperChatCount,
                metrics.GiftCount, metrics.GuardCount, metrics.RedPocketCount, metrics.PayingUsers
            })
        };
        if (user is null)
        {
            evidence.Add(Item("m5", labels.Combinations, new
            {
                report.CombinationCount,
                InteractionUsersDenominator = report.Totals.InteractionUsers,
                MostCommonCombinations = combinations.Take(COMBINATION_LIMIT).Select(group => new
                {
                    Rooms = group.RoomIds.Where(aliases.ContainsKey).Take(ROOM_LIMIT).Select(id => aliases[id]).ToArray(),
                    RoomCount = group.RoomIds.Length, group.Users, group.ObservedAmount
                }).ToArray(),
                RoomCountDistribution = report.RoomDistribution.Take(ROOM_LIMIT).ToArray(),
                StreamerCountDistribution = report.StreamerDistribution.Take(ROOM_LIMIT).ToArray()
            }));
        }
        return evidence;
    }

    private static object RoomMetrics(OperationsAnalyticsReport report, OperationsAnalyticsUserDetail? user, IReadOnlyDictionary<string, string> aliases)
    {
        if (user is null)
        {
            return new
            {
                AvailableRooms = report.Rooms.Length,
                Rooms = report.Rooms.Where(room => aliases.ContainsKey(room.RoomId))
                    .OrderByDescending(room => room.Metrics.InteractionUsers).Take(ROOM_LIMIT).Select(room => new
                    {
                        Room = aliases[room.RoomId], room.ExclusiveUsers, ExclusiveDenominator = room.Metrics.InteractionUsers,
                        room.Metrics.InteractionUsers, room.Metrics.PayingUsers, room.Metrics.ObservedAmount, room.Metrics.DanmuCount
                    }).ToArray()
            };
        }
        return new
        {
            AvailableRooms = user.Rooms.Length,
            Rooms = user.Rooms.Where(room => aliases.ContainsKey(room.RoomId))
                .OrderByDescending(room => room.Metrics.DanmuCount).Take(ROOM_LIMIT).Select(room => new
                {
                    Room = aliases[room.RoomId], room.Metrics.DanmuCount, room.Metrics.GiftCount, room.Metrics.SuperChatCount,
                    room.Metrics.GuardCount, room.Metrics.RedPocketCount, room.Metrics.ObservedAmount
                }).ToArray()
        };
    }

    private static Dictionary<int, long> HourCounts(IReadOnlyDictionary<int, long> source) =>
        Enumerable.Range(0, 24).ToDictionary(hour => hour, hour => source.GetValueOrDefault(hour));

    private static AiAudienceEvidence Item(string id, string label, object value) => new()
    {
        Id = id, Kind = "Metrics", Label = label, Text = JsonSerializer.Serialize(value, JsonFiles.Options)
    };

    private static (string Scope, string Rooms, string Times, string Contributions, string Combinations) Labels(string language) => language switch
    {
        "en-US" => ("Date range and coverage", "Room interactions", "Interaction times", "Observed contributions", "Room combinations"),
        "ja-JP" => ("集計範囲と対象データ", "ルーム別の反応", "反応した時間帯", "内訳と観測金額", "ルームの組み合わせ"),
        _ => ("分析范围与覆盖", "直播间互动", "互动时段", "分类流水", "房间组合")
    };
}
