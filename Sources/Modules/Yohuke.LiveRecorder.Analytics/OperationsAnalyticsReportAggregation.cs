using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsReportAggregation(
    OperationsAnalyticsReportInput input, IReadOnlyDictionary<long, OperationsAnalyticsRoom> rooms)
{
    private const int EVIDENCE_LIMIT = 96;

    private readonly Dictionary<string, long> roomOrder = rooms.ToDictionary(room => room.Value.Id, room => room.Key, StringComparer.Ordinal);
    private readonly Dictionary<string, OperationsAnalyticsMetrics> roomTotals =
        input.Rooms.ToDictionary(room => room.Id, _ => new OperationsAnalyticsMetrics(), StringComparer.Ordinal);
    private readonly Dictionary<string, string> streamerIds = input.Rooms.ToDictionary(room => room.Id,
        room => string.IsNullOrWhiteSpace(room.StreamerId) ? "room:" + room.Id : room.StreamerId, StringComparer.Ordinal);
    private readonly Dictionary<string, OperationsAnalyticsUserAccumulator> users = new(StringComparer.Ordinal);
    private readonly Dictionary<DateOnly, OperationsAnalyticsDayAccumulator> days = [];
    private readonly Dictionary<int, long> hours = [];
    private readonly Dictionary<(string Cohort, string RoomId, string Kind), decimal> revenueFlows = [];
    private readonly OperationsAnalyticsEvidenceSampling evidence = new(EVIDENCE_LIMIT);
    private readonly OperationsAnalyticsMetrics totals = new();

    internal void Add(OperationsAnalyticsRoom room, OperationsAnalyticsIndex index, OperationsAnalyticsIndexRow row)
    {
        OperationsAnalyticsMetricAggregation.Add(totals, row);
        OperationsAnalyticsMetricAggregation.Add(roomTotals[room.Id], row);
        OperationsAnalyticsMetricAggregation.AddHours(hours, row.InteractionsByHour);
        if (!days.TryGetValue(row.Date, out var day))
        {
            day = new(row.Date);
            days.Add(row.Date, day);
        }
        day.Add(row);

        if (row.UserId is { } uid)
        {
            if (!users.TryGetValue(uid, out var user))
            {
                user = new(uid);
                users.Add(uid, user);
            }

            user.Add(room.Id, row);
            AddEvidence(room.Id, index, row, user);
        }
        else
        {
            AddRevenueFlow("Unidentified", room.Id, row.SuperChatAmount,
                row.ObservedAmount - row.SuperChatAmount - row.GuardAmount, row.GuardAmount);
            AddEvidence(room.Id, index, row, null);
        }
    }

    internal OperationsAnalyticsReportData Build(OperationsAnalyticsCoverage coverage, CancellationToken cancellationToken)
    {
        var audience = new OperationsAnalyticsAudienceAggregation(roomOrder, roomTotals, streamerIds);
        var artifacts = new List<OperationsAnalyticsUserArtifact>(users.Count);
        foreach (var user in users.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifact = user.Build(roomOrder);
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
            Report = new()
            {
                ReportId = input.ReportId,
                Fingerprint = input.Fingerprint,
                Query = input.Query,
                TimeZone = input.TimeZone,
                Coverage = coverage,
                Totals = totals,
                Rooms = audience.BuildRooms(),
                ExclusiveUsers = audience.ExclusiveUsers,
                Overlaps = audience.BuildOverlaps(),
                RoomDistribution = audience.BuildRoomDistribution(),
                StreamerDistribution = audience.BuildStreamerDistribution(),
                Days = days.OrderBy(day => day.Key).Select(day => day.Value.Build()).ToArray(),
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
                InteractionsByHour = hours
            },
            Combinations = combinations,
            Users = artifacts.ToArray(),
            Evidence = evidence.Build()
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
