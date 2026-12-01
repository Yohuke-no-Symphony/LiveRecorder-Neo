using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsUserRoomAccumulator(string roomId)
{
    private readonly OperationsAnalyticsMetrics metrics = new();
    private readonly Dictionary<int, long> hours = [];
    private DateTime? firstInteractionAtUtc;
    private DateTime? firstRevenueAtUtc;

    internal void Add(OperationsAnalyticsIndexRow row, int? localHour)
    {
        OperationsAnalyticsMetricAggregation.Add(metrics, row);
        OperationsAnalyticsMetricAggregation.AddHours(hours, row, localHour);
        firstInteractionAtUtc = OperationsAnalyticsMetricAggregation.Earliest(firstInteractionAtUtc, row.FirstInteractionAtUtc);
        firstRevenueAtUtc = OperationsAnalyticsMetricAggregation.Earliest(firstRevenueAtUtc, row.FirstRevenueAtUtc);
    }

    internal OperationsAnalyticsUserRoom Build()
    {
        metrics.InteractionUsers = 1;
        metrics.PayingUsers = metrics.ObservedAmount > 0 ? 1 : 0;
        return new()
        {
            RoomId = roomId,
            Metrics = metrics,
            FirstInteractionAtUtc = firstInteractionAtUtc,
            FirstRevenueAtUtc = firstRevenueAtUtc,
            InteractionsByHour = hours
        };
    }
}
