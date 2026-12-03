using System.Globalization;
using System.Text.Json;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsAiEvidenceMetrics
{
    private const int ROOM_LIMIT = 12;
    private const int COMBINATION_LIMIT = 8;
    private const int ACTIVITY_LIMIT = 8;
    private const int GUARD_ROOM_LIMIT = 6;
    internal const string CROSS_ROOM_EVIDENCE_ID = "m6";
    internal const string TIME_ACTIVITY_EVIDENCE_ID = "m7";
    internal const string PAYMENT_COHORTS_EVIDENCE_ID = "m8";
    internal const string GUARD_MEMBERSHIP_EVIDENCE_ID = "m9";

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

    internal static IReadOnlyList<OperationsAiRoomAlias> DisplayRoomAliases(OperationsAnalyticsReport report, string language) =>
        RoomAliases(report, language).Select(pair => new OperationsAiRoomAlias(pair.Value, pair.Key)).ToArray();

    internal static List<AiAudienceEvidence> Build(OperationsAnalyticsReport report, OperationsAnalyticsUserDetail? user,
        OperationsAnalyticsCombination[] combinations, IReadOnlyDictionary<string, string> aliases, string language,
        IReadOnlyList<OperationsAnalyticsActivitySample>? activitySamples = null,
        IReadOnlyDictionary<string, AiAudienceArchiveSource>? sourcesBySession = null,
        IReadOnlyList<OperationsGuardRoom>? guardRooms = null)
    {
        var labels = Labels(language);
        var metrics = user?.Metrics ?? report.Totals;
        var evidence = new List<AiAudienceEvidence>
        {
            Item("m1", labels.Scope, new
            {
                report.Query.StartDate, report.Query.EndDate, report.TimeZone, report.Coverage,
                report.FromUtc, report.ToUtc,
                OperatingDayStartMinute = report.Query.Parameters?.OperatingDayStartMinute ?? 0,
                CrossRoomWindowMinutes = report.Query.Parameters?.CrossRoomWindowMinutes,
                ContinuousGapMinutes = report.Query.Parameters?.ContinuousGapMinutes,
                RevisitDays = report.Query.Parameters?.RevisitDays,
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
        AddActivityEvidence(evidence, report, user, aliases, labels.CrossRoom, labels.Activity, labels.Cohorts,
            activitySamples ?? [], sourcesBySession);
        AddGuardMembershipEvidence(evidence, user, guardRooms ?? [], aliases, language);
        return evidence;
    }

    private static void AddGuardMembershipEvidence(List<AiAudienceEvidence> evidence, OperationsAnalyticsUserDetail? user,
        IReadOnlyList<OperationsGuardRoom> guardRooms, IReadOnlyDictionary<string, string> aliases, string language)
    {
        object[] rooms;
        int scopedRooms;
        if (user is not null)
        {
            var scoped = user.GuardMemberships.Where(room => aliases.ContainsKey(room.RoomId)).ToArray();
            scopedRooms = scoped.Length;
            rooms = scoped.OrderByDescending(room => room.Status == "Observed").ThenByDescending(room => room.GuardCount)
                .Take(GUARD_ROOM_LIMIT).Select(room => new
                {
                    Room = aliases[room.RoomId], room.SnapshotId, room.ObservedAtUtc, room.Status,
                    room.GuardLevel, room.AccompanyDays, room.GuardCount, room.GuardAmount
                }).ToArray();
        }
        else
        {
            var scoped = guardRooms.Where(room => aliases.ContainsKey(room.RoomId)).ToArray();
            scopedRooms = scoped.Length;
            rooms = scoped.OrderByDescending(room => room.CoveredUsers)
                .ThenByDescending(room => room.Groups.Sum(group => group.InteractionUsers))
                .Take(GUARD_ROOM_LIMIT).Select(room => new
                {
                    Room = aliases[room.RoomId], room.SnapshotId, room.ObservedAtUtc, room.Status,
                    room.CoveredUsers, room.Groups
                }).ToArray();
        }
        if (rooms.Length == 0)
        {
            return;
        }

        var (label, guidance) = language switch
        {
            "en-US" => ("Bilibili guard observations and recorded payments",
                "Accompany days are the value reported by Bilibili's companionship leaderboard. They cannot establish consecutive membership or total days paid for. Tiers: 1 Governor, 2 Admiral, 3 Captain. Null and NotListed mean unknown; zero days is a reported value. Stale observations describe the observation date. Guard purchases and paid amounts come from the report's recordings. Each group's paying rate covers all recorded payment categories and uses its interacting users in that room."),
            "ja-JP" => ("Bilibili 大航海の観測と記録された支払い",
                "陪伴日数は Bilibili の陪伴ランキングが返した数値です。連続加入日数や累計支払日数は確認できません。等級は 1 総督、2 提督、3 艦長です。null と NotListed は不明、0 日は観測値です。古い観測は記録時点の情報です。購入件数と支払額はレポート範囲内の録画記録に基づきます。課金率は全課金種別が対象で、分母はそのルームで反応した当該グループのユーザー数です。"),
            _ => ("B 站大航海观测与录播付费",
                "陪伴天数是 B 站陪伴榜返回的数值，无法确认连续在舰时长或累计付费天数。档位为 1 总督、2 提督、3 舰长。null 和 NotListed 表示未知，0 天是实测值。较早观测只描述当时的情况。大航海购买次数和实付金额来自报表范围内的录播。分组付费率涵盖所有已记录的付费类型，以该直播间该组的互动人数为分母。")
        };
        evidence.Add(Item(GUARD_MEMBERSHIP_EVIDENCE_ID, label, new
        {
            Source = "BilibiliGuardRoster",
            Guidance = guidance,
            ScopedRooms = scopedRooms,
            Rooms = rooms
        }));
    }

    private static void AddActivityEvidence(List<AiAudienceEvidence> evidence, OperationsAnalyticsReport report,
        OperationsAnalyticsUserDetail? user, IReadOnlyDictionary<string, string> aliases, string roomLabel, string timeLabel,
        string paymentLabel, IReadOnlyList<OperationsAnalyticsActivitySample> samples,
        IReadOnlyDictionary<string, AiAudienceArchiveSource>? sourcesBySession)
    {
        if (user is not null)
        {
            if (user.Activity is { } personal)
            {
                evidence.Add(Item(CROSS_ROOM_EVIDENCE_ID, roomLabel, new
                {
                    personal.HasShortRoomOverlap, Samples = Locations("CrossRoom", samples, sourcesBySession)
                }));
                evidence.Add(Item(TIME_ACTIVITY_EVIDENCE_ID, timeLabel, new
                {
                    personal.ActiveDays, personal.ActiveSessions, personal.RevisitEligible, personal.Returned,
                    personal.ContinuousSegments, personal.LongestContinuousDurationMs,
                    Samples = Locations("Continuous", samples, sourcesBySession)
                }));
            }
            return;
        }
        if (report.ActivityInsights is not { } activity)
        {
            return;
        }

        var roomActivity = activity.Rooms.ToDictionary(room => room.RoomId, StringComparer.Ordinal);
        evidence.Add(Item(CROSS_ROOM_EVIDENCE_ID, roomLabel, new
        {
            PairCount = activity.CrossRoomOverlaps.Length,
            Pairs = activity.CrossRoomOverlaps.Where(pair => aliases.ContainsKey(pair.RoomId) && aliases.ContainsKey(pair.OtherRoomId))
                .OrderByDescending(pair => pair.Users).ThenBy(pair => pair.RoomId, StringComparer.Ordinal)
                .ThenBy(pair => pair.OtherRoomId, StringComparer.Ordinal).Take(ACTIVITY_LIMIT)
                .Select(pair => new
                {
                    Room = aliases[pair.RoomId], OtherRoom = aliases[pair.OtherRoomId], pair.Users,
                    RoomSpeakingUsers = roomActivity.GetValueOrDefault(pair.RoomId)?.SpeakingUsers,
                    OtherRoomSpeakingUsers = roomActivity.GetValueOrDefault(pair.OtherRoomId)?.SpeakingUsers
                }).ToArray(),
            Samples = Locations("CrossRoom", samples, sourcesBySession)
        }));
        evidence.Add(Item(TIME_ACTIVITY_EVIDENCE_ID, timeLabel, new
        {
            activity.Revisit, activity.Continuous,
            ActiveDayBucketCount = activity.ActiveDays.Length,
            ActiveSessionBucketCount = activity.ActiveSessions.Length,
            MostCommonActiveDayCounts = activity.ActiveDays.OrderByDescending(bucket => bucket.Users)
                .ThenBy(bucket => bucket.Count).Take(ACTIVITY_LIMIT).ToArray(),
            MostCommonActiveSessionCounts = activity.ActiveSessions.OrderByDescending(bucket => bucket.Users)
                .ThenBy(bucket => bucket.Count).Take(ACTIVITY_LIMIT).ToArray(),
            RoomCohorts = activity.Rooms.Where(room => aliases.ContainsKey(room.RoomId))
                .OrderByDescending(room => room.SpeakingUsers).ThenBy(room => room.RoomId, StringComparer.Ordinal)
                .Take(ACTIVITY_LIMIT).Select(room => new
                {
                    Room = aliases[room.RoomId],
                    room.SingleRoom, room.MultiRoom
                }).ToArray(),
            Samples = Locations("Continuous", samples, sourcesBySession)
        }));
        evidence.Add(Item(PAYMENT_COHORTS_EVIDENCE_ID, paymentLabel, new { activity.StickinessPayments, activity.CrossRoomPayments }));
    }

    private static object[] Locations(string kind, IReadOnlyList<OperationsAnalyticsActivitySample> samples,
        IReadOnlyDictionary<string, AiAudienceArchiveSource>? sourcesBySession)
    {
        if (sourcesBySession is null)
        {
            return [];
        }

        return samples.Where(sample => sample.Kind == kind).Select(sample => new
        {
            OperatingDate = sample.Date,
            SpanMs = (sample.Last.Sample.OccurredAtUtc - sample.First.Sample.OccurredAtUtc).TotalMilliseconds,
            First = Location(sample.First),
            Last = Location(sample.Last)
        }).ToArray();

        object Location(OperationsAnalyticsEvidenceReference reference)
        {
            var source = sourcesBySession[reference.SessionId];
            var occurred = reference.Sample.OccurredAtUtc;
            return new { source.Room, SourceId = source.Id, OffsetMs = (occurred - source.StartedAtUtc).TotalMilliseconds, OccurredAtUtc = occurred };
        }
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

    private static (string Scope, string Rooms, string Times, string Contributions, string Combinations, string CrossRoom, string Activity,
        string Cohorts) Labels(string language) => language switch
    {
        "en-US" => ("Date range and coverage", "Room interactions", "Interaction times", "Observed contributions", "Room combinations",
            "Chats close in time across rooms", "Chat activity, return visits, and continuous interaction", "Payments by chat activity group"),
        "ja-JP" => ("集計範囲と対象データ", "ルーム別の反応", "反応した時間帯", "内訳と観測金額", "ルームの組み合わせ",
            "短時間のルーム横断コメント", "コメント活動・再訪・継続交流", "活動グループ別の支払い"),
        _ => ("分析范围与覆盖", "直播间互动", "互动时段", "分类流水", "房间组合", "短时跨房发言", "活跃、回访与连续互动", "按发言行为分组的付费")
    };
}
