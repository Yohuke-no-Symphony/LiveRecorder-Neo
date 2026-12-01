using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsPaymentCohortAccumulator(string key)
{
    private long users;
    private long superChatUsers;
    private long giftUsers;
    private long guardUsers;
    private decimal superChat;
    private decimal gift;
    private decimal guard;

    internal void Add(OperationsAnalyticsMetrics metrics)
    {
        users++;
        superChatUsers += metrics.SuperChatAmount > 0 ? 1 : 0;
        giftUsers += metrics.GiftAmount > 0 ? 1 : 0;
        guardUsers += metrics.GuardAmount > 0 ? 1 : 0;
        superChat += metrics.SuperChatAmount;
        gift += metrics.GiftAmount;
        guard += metrics.GuardAmount;
    }

    internal OperationsAnalyticsPaymentCohort Build() =>
        new(key, users, new(superChatUsers, superChat), new(giftUsers, gift), new(guardUsers, guard));
}
