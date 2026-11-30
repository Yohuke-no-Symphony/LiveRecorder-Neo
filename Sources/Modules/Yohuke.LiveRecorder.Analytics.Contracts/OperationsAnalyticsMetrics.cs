namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>互动人数、付费人数、分类互动及与场次统计一致的观测金额。</summary>
public sealed class OperationsAnalyticsMetrics
{
    public long InteractionUsers { get; set; }
    public long PayingUsers { get; set; }
    public long DanmuCount { get; set; }
    public long GiftCount { get; set; }
    public long GiftQuantity { get; set; }
    public long SuperChatCount { get; set; }
    public long GuardCount { get; set; }
    public long GuardQuantity { get; set; }
    public long RedPocketCount { get; set; }
    public long UnknownRedPocketAmountCount { get; set; }
    public long UnknownAmountCount { get; set; }
    public long UnknownGiftQuantity { get; set; }
    public decimal KnownRedPocketAmount { get; set; }
    public decimal ObservedAmount { get; set; }
    public decimal SuperChatAmount { get; set; }
    public decimal GiftAmount { get; set; }
    public decimal GuardAmount { get; set; }
    public decimal QuotedAmount { get; set; }
}
