using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsDayAccumulator(DateOnly date)
{
    private readonly OperationsAnalyticsMetrics metrics = new();
    private readonly HashSet<string> users = new(StringComparer.Ordinal);
    private readonly HashSet<string> payingUsers = new(StringComparer.Ordinal);

    internal void Add(OperationsAnalyticsIndexRow row)
    {
        OperationsAnalyticsMetricAggregation.Add(metrics, row);
        if (row.UserId is { } uid)
        {
            users.Add(uid);
            if (row.ObservedAmount > 0)
            {
                payingUsers.Add(uid);
            }
        }
    }

    internal OperationsAnalyticsReportDay Build()
    {
        metrics.InteractionUsers = users.Count;
        metrics.PayingUsers = payingUsers.Count;
        return new() { Date = date, Metrics = metrics };
    }
}
