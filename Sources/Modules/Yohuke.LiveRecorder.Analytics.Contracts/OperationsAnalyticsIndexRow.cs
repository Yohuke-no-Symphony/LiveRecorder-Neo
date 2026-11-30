using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个本地日期内同一 UID 的互动与流水，空 UID 行汇总无法识别发送者的记录。</summary>
public sealed class OperationsAnalyticsIndexRow
{
    public DateOnly Date { get; init; }
    public string? UserId { get; init; }
    public DateTime? FirstInteractionAtUtc { get; set; }
    public DateTime? FirstRevenueAtUtc { get; set; }
    public long DanmuCount { get; set; }
    public long GiftCount { get; set; }
    public long GiftQuantity { get; set; }
    public long SuperChatCount { get; set; }
    public long GuardCount { get; set; }
    public long GuardQuantity { get; set; }
    public long RedPocketCount { get; set; }
    public decimal KnownRedPocketAmount { get; set; }
    public long UnknownRedPocketAmountCount { get; set; }
    public decimal GoldGiftValue { get; set; }
    public decimal ProtocolPaidAmount { get; set; }
    public decimal QuotedAmount { get; set; }
    public decimal SuperChatAmount { get; set; }
    public decimal GuardAmount { get; set; }
    public long UnknownAmountCount { get; set; }
    public long UnknownGiftQuantity { get; set; }
    public long UnidentifiedFinancialEvents { get; set; }
    public Dictionary<int, long> InteractionsByHour { get; init; } = [];
    public List<OperationsAnalyticsDanmuSample> DanmuSamples { get; init; } = [];

    [JsonIgnore]
    public decimal ObservedAmount => GoldGiftValue + ProtocolPaidAmount;
}
