using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsReportAggregation
{
    private readonly OperationsAnalyticsReportInput input;
    private readonly Dictionary<string, long> roomOrder;
    private readonly Dictionary<string, OperationsAnalyticsMetrics> roomTotals;
    private readonly Dictionary<string, string> streamerIds;
    private readonly Dictionary<string, OperationsAnalyticsUserAccumulator> users = new(StringComparer.Ordinal);
    private readonly Dictionary<DateOnly, OperationsAnalyticsDayAccumulator> days = [];
    private readonly Dictionary<int, long> hours = [];
    private readonly Dictionary<(string Cohort, string RoomId, string Kind), decimal> revenueFlows = [];
    private readonly OperationsAnalyticsEvidenceSampling evidence;
    private readonly OperationsAnalyticsActivityAggregation? activity;
    private readonly OperationsAnalyticsMetrics totals = new();

    internal OperationsAnalyticsReportAggregation(OperationsAnalyticsReportInput input,
        IReadOnlyDictionary<long, OperationsAnalyticsRoom> rooms, TimeZoneInfo zone)
    {
        this.input = input;
        roomOrder = rooms.ToDictionary(room => room.Value.Id, room => room.Key, StringComparer.Ordinal);
        roomTotals = input.Rooms.ToDictionary(room => room.Id, _ => new OperationsAnalyticsMetrics(), StringComparer.Ordinal);
        streamerIds = input.Rooms.ToDictionary(room => room.Id,
            room => string.IsNullOrWhiteSpace(room.StreamerId) ? "room:" + room.Id : room.StreamerId, StringComparer.Ordinal);
        evidence = new(input.Query.Uid is null ? input.Query.Parameters?.GroupDanmuSampleLimit ??
            OperationsAnalyticsParameters.MAX_GROUP_DANMU_SAMPLES : 0);
        if (input.Query.Parameters is { } parameters)
        {
            activity = new(parameters, input.Query.EndDate, input.AsOfUtc, zone, roomOrder);
        }
    }

    internal void Add(OperationsAnalyticsRoom room, OperationsAnalyticsIndex index, OperationsAnalyticsIndexRow row, DateOnly date, int? localHour)
    {
        OperationsAnalyticsMetricAggregation.Add(totals, row);
        OperationsAnalyticsMetricAggregation.Add(roomTotals[room.Id], row);
        OperationsAnalyticsMetricAggregation.AddHours(hours, row, localHour);
        if (!days.TryGetValue(date, out var day))
        {
            day = new(date);
            days.Add(date, day);
        }
        day.Add(row);

        if (row.UserId is { } uid)
        {
            if (!users.TryGetValue(uid, out var user))
            {
                user = new(uid, input.Query.Parameters?.UserDanmuSampleLimit ?? OperationsAnalyticsParameters.MAX_USER_DANMU_SAMPLES);
                users.Add(uid, user);
            }

            user.Add(room.Id, row, localHour);
            AddEvidence(room.Id, index, row, user);
        }
        else
        {
            AddRevenueFlow("Unidentified", room.Id, row.SuperChatAmount,
                row.ObservedAmount - row.SuperChatAmount - row.GuardAmount, row.GuardAmount);
            AddEvidence(room.Id, index, row, null);
        }
    }

    internal void AddMinuteMessages(OperationsAnalyticsReportCursor cursor, DateOnly date, int hour,
        List<OperationsAnalyticsActivityEvent> messages, CancellationToken cancellationToken)
    {
        var row = cursor.Row;
        if (row.DanmuCount != (row.DanmuFacts?.Count ?? 0))
        {
            throw new InvalidDataException("The index danmu count does not match its timestamp facts.");
        }
        if (row.DanmuFacts is not { Count: > 0 } facts)
        {
            return;
        }
        if (activity is not null && cursor.FirstSpeakingRow())
        {
            activity.AddSession(row.UserId!, cursor.Room.Id);
        }

        var minute = cursor.Minute;
        var hasEvidence = false;
        foreach (var fact in facts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fact.OffsetTicks is < 0 or >= (int)TimeSpan.TicksPerMinute)
            {
                throw new InvalidDataException("The index contains a danmu timestamp outside its minute.");
            }
            var item = new OperationsAnalyticsActivityEvent(row.UserId, cursor.Room.Id, date, minute.AddTicks(fact.OffsetTicks),
                hour, cursor.Index.SessionId, cursor.Index.Fingerprint, fact);
            if (!hasEvidence && item.BuildReference() is { } reference)
            {
                evidence.Add(date, reference);
                if (row.UserId is { } uid)
                {
                    users[uid].AddEvidence(date, reference);
                }
                hasEvidence = true;
            }
            if (activity is not null && row.UserId is not null)
            {
                messages.Add(item);
            }
        }
    }

    internal void AddOrderedMessages(List<OperationsAnalyticsActivityEvent> messages, CancellationToken cancellationToken)
    {
        if (activity is null)
        {
            return;
        }
        messages.Sort(static (left, right) =>
        {
            var time = left.OccurredAtUtc.CompareTo(right.OccurredAtUtc);
            if (time != 0)
            {
                return time;
            }
            var room = string.CompareOrdinal(left.RoomId, right.RoomId);
            if (room != 0)
            {
                return room;
            }
            var session = string.CompareOrdinal(left.SessionId, right.SessionId);
            return session != 0 ? session : left.Fact.Sequence.CompareTo(right.Fact.Sequence);
        });
        foreach (var message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            activity.AddDanmu(message);
        }
    }

    internal OperationsAnalyticsReportData Build(OperationsAnalyticsCoverage coverage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var summary = new OperationsAnalyticsReport
        {
            ReportId = input.ReportId,
            Fingerprint = input.Fingerprint,
            Query = input.Query,
            TimeZone = input.TimeZone,
            FromUtc = input.FromUtc,
            ToUtc = input.ToUtc,
            Coverage = coverage,
            Totals = totals,
            Days = days.OrderBy(day => day.Key).Select(day => day.Value.Build()).ToArray(),
            InteractionsByHour = hours
        };
        if (input.Query.Uid is { } uid)
        {
            return BuildUserReport(summary, uid);
        }

        var audience = new OperationsAnalyticsAudienceAggregation(roomOrder, roomTotals, streamerIds);
        var artifacts = new List<OperationsAnalyticsUserArtifact>(users.Count);
        foreach (var user in users.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifact = user.Build(roomOrder);
            if (activity is not null)
            {
                artifact = activity.AddUser(artifact);
            }
            var detail = artifact.Detail;
            audience.Add(detail);
            var cohort = detail.Rooms.Length == 1 ? "SingleRoom" : "MultiRoom";
            foreach (var room in detail.Rooms)
            {
                AddRevenueFlow(cohort, room.RoomId, room.Metrics.SuperChatAmount, room.Metrics.GiftAmount, room.Metrics.GuardAmount);
            }
            artifacts.Add(artifact);
        }
        totals.InteractionUsers = artifacts.Count;
        totals.PayingUsers = audience.PayingUsers;

        var combinations = audience.BuildCombinations();
        return new()
        {
            Report = summary with
            {
                Rooms = audience.BuildRooms(),
                ExclusiveUsers = audience.ExclusiveUsers,
                Overlaps = audience.BuildOverlaps(),
                RoomDistribution = audience.BuildRoomDistribution(),
                StreamerDistribution = audience.BuildStreamerDistribution(),
                RevenueFlows = revenueFlows.OrderBy(flow => roomOrder[flow.Key.RoomId])
                    .ThenBy(flow => flow.Key.Cohort, StringComparer.Ordinal).ThenBy(flow => flow.Key.Kind, StringComparer.Ordinal)
                    .Select(flow => new OperationsAnalyticsRevenueFlow
                    {
                        Cohort = flow.Key.Cohort,
                        RoomId = flow.Key.RoomId,
                        Kind = flow.Key.Kind,
                        Amount = flow.Value
                    }).ToArray(),
                FirstFlows = audience.BuildFirstFlows(),
                CombinationCount = combinations.Length,
                ActivityInsights = activity?.Build()
            },
            Combinations = combinations,
            Users = artifacts.ToArray(),
            Evidence = evidence.Build(),
            ActivitySamples = activity?.BuildSamples() ?? []
        };
    }

    private OperationsAnalyticsReportData BuildUserReport(OperationsAnalyticsReport summary, string uid)
    {
        var artifact = users.GetValueOrDefault(uid)?.Build(roomOrder);
        if (artifact is not null && activity is not null)
        {
            artifact = activity.AddUser(artifact);
        }
        var roomDetails = artifact?.Detail.Rooms.ToDictionary(room => room.RoomId, StringComparer.Ordinal);
        return new()
        {
            Report = summary with
            {
                Totals = artifact?.Detail.Metrics ?? summary.Totals,
                Rooms = roomTotals.OrderBy(room => roomOrder[room.Key]).Select(room => new OperationsAnalyticsReportRoom
                {
                    RoomId = room.Key,
                    Metrics = roomDetails?.GetValueOrDefault(room.Key)?.Metrics ?? room.Value
                }).ToArray()
            },
            Users = artifact is null ? [] : [artifact]
        };
    }

    private void AddEvidence(string roomId, OperationsAnalyticsIndex index, OperationsAnalyticsIndexRow row,
        OperationsAnalyticsUserAccumulator? user)
    {
        foreach (var sample in row.DanmuSamples)
        {
            var reference = new OperationsAnalyticsEvidenceReference
            {
                SessionId = index.SessionId,
                Fingerprint = index.Fingerprint,
                RoomId = roomId,
                UserId = row.UserId,
                Sample = sample
            };
            evidence.Add(row.Date, reference);
            user?.AddEvidence(row.Date, reference);
        }
    }

    private void AddRevenueFlow(string cohort, string roomId, decimal superChat, decimal gift, decimal guard)
    {
        AddRevenue((cohort, roomId, "SuperChat"), superChat);
        AddRevenue((cohort, roomId, "Gift"), gift);
        AddRevenue((cohort, roomId, "Guard"), guard);
    }

    private void AddRevenue((string Cohort, string RoomId, string Kind) key, decimal amount)
    {
        if (amount != 0)
        {
            revenueFlows[key] = revenueFlows.GetValueOrDefault(key) + amount;
        }
    }
}
