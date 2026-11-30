using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsUserAccumulator(string uid)
{
    private const int EVIDENCE_LIMIT = 24;
    private readonly Dictionary<string, OperationsAnalyticsUserRoomAccumulator> rooms = new(StringComparer.Ordinal);
    private readonly OperationsAnalyticsEvidenceSampling evidence = new(EVIDENCE_LIMIT);

    internal void Add(string roomId, OperationsAnalyticsIndexRow row)
    {
        if (!rooms.TryGetValue(roomId, out var room))
        {
            room = new(roomId);
            rooms.Add(roomId, room);
        }
        room.Add(row);
    }

    internal void AddEvidence(DateOnly date, OperationsAnalyticsEvidenceReference sample) => evidence.Add(date, sample);

    internal OperationsAnalyticsUserArtifact Build(IReadOnlyDictionary<string, long> roomOrder)
    {
        var roomFacts = rooms.OrderBy(room => roomOrder[room.Key]).Select(room => room.Value.Build()).ToArray();
        var metrics = roomFacts[0].Metrics;
        var hours = roomFacts[0].InteractionsByHour;
        if (roomFacts.Length > 1)
        {
            metrics = new() { InteractionUsers = 1 };
            hours = [];
            foreach (var room in roomFacts)
            {
                OperationsAnalyticsMetricAggregation.Add(metrics, room.Metrics);
                OperationsAnalyticsMetricAggregation.AddHours(hours, room.InteractionsByHour);
            }
            metrics.PayingUsers = metrics.ObservedAmount > 0 ? 1 : 0;
        }

        return new()
        {
            Detail = new()
            {
                Uid = uid,
                Rooms = roomFacts,
                Metrics = metrics,
                FirstInteractionAtUtc = roomFacts.Min(room => room.FirstInteractionAtUtc),
                FirstRevenueAtUtc = roomFacts.Min(room => room.FirstRevenueAtUtc),
                InteractionsByHour = hours
            },
            Evidence = evidence.Build()
        };
    }
}
