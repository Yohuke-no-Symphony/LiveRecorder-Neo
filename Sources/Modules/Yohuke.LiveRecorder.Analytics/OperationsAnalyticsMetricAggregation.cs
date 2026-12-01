using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsMetricAggregation
{
    internal static void Add(OperationsAnalyticsMetrics metrics, OperationsAnalyticsIndexRow row)
    {
        metrics.DanmuCount += row.DanmuCount;
        metrics.GiftCount += row.GiftCount;
        metrics.GiftQuantity += row.GiftQuantity;
        metrics.SuperChatCount += row.SuperChatCount;
        metrics.GuardCount += row.GuardCount;
        metrics.GuardQuantity += row.GuardQuantity;
        metrics.RedPocketCount += row.RedPocketCount;
        metrics.UnknownRedPocketAmountCount += row.UnknownRedPocketAmountCount;
        metrics.UnknownAmountCount += row.UnknownAmountCount;
        metrics.UnknownGiftQuantity += row.UnknownGiftQuantity;
        metrics.KnownRedPocketAmount += row.KnownRedPocketAmount;
        metrics.ObservedAmount += row.ObservedAmount;
        metrics.SuperChatAmount += row.SuperChatAmount;
        metrics.GiftAmount += row.ObservedAmount - row.SuperChatAmount - row.GuardAmount;
        metrics.GuardAmount += row.GuardAmount;
        metrics.QuotedAmount += row.QuotedAmount;
    }

    internal static void Add(OperationsAnalyticsMetrics metrics, OperationsAnalyticsMetrics source)
    {
        metrics.DanmuCount += source.DanmuCount;
        metrics.GiftCount += source.GiftCount;
        metrics.GiftQuantity += source.GiftQuantity;
        metrics.SuperChatCount += source.SuperChatCount;
        metrics.GuardCount += source.GuardCount;
        metrics.GuardQuantity += source.GuardQuantity;
        metrics.RedPocketCount += source.RedPocketCount;
        metrics.UnknownRedPocketAmountCount += source.UnknownRedPocketAmountCount;
        metrics.UnknownAmountCount += source.UnknownAmountCount;
        metrics.UnknownGiftQuantity += source.UnknownGiftQuantity;
        metrics.KnownRedPocketAmount += source.KnownRedPocketAmount;
        metrics.ObservedAmount += source.ObservedAmount;
        metrics.SuperChatAmount += source.SuperChatAmount;
        metrics.GiftAmount += source.GiftAmount;
        metrics.GuardAmount += source.GuardAmount;
        metrics.QuotedAmount += source.QuotedAmount;
    }

    internal static void AddHours(Dictionary<int, long> target, IReadOnlyDictionary<int, long> source)
    {
        foreach (var (hour, count) in source)
        {
            target[hour] = target.GetValueOrDefault(hour) + count;
        }
    }

    internal static void AddHours(Dictionary<int, long> target, OperationsAnalyticsIndexRow row, int? localHour)
    {
        if (localHour is not { } hour)
        {
            AddHours(target, row.InteractionsByHour);
            return;
        }

        var count = row.DanmuCount + row.GiftCount + row.SuperChatCount + row.GuardCount + row.RedPocketCount;
        if (count > 0)
        {
            target[hour] = target.GetValueOrDefault(hour) + count;
        }
    }

    internal static DateTime? Earliest(DateTime? left, DateTime? right)
    {
        if (right is null || left < right)
        {
            return left;
        }
        return right;
    }
}
