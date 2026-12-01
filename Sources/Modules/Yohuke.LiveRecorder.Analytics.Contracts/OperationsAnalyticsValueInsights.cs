namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>报表整体的互动到付费房间流向和付费方式组合。</summary>
public sealed record OperationsAnalyticsValueInsights(OperationsAnalyticsPayingRoomFlow[] InteractionToPayingRooms,
    OperationsAnalyticsPaymentMethodCombination[] PaymentMethods)
{
    public int PayingRoomCountLimit { get; init; } = OperationsAnalyticsParameters.DEFAULT_PAYING_ROOM_COUNT_LIMIT;
}
