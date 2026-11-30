namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>用户的报表整体排名、流水与房间关联。</summary>
public sealed record OperationsAnalyticsRankingItem
{
    public int Rank { get; init; }
    public string Uid { get; init; } = "";
    public string? UserName { get; init; }
    public long InteractionCount { get; init; }
    public int RoomCount => Rooms.Length;
    public decimal ObservedAmount { get; init; }
    public decimal? RevenueShare { get; init; }
    public decimal SuperChatAmount { get; init; }
    public decimal GiftAmount { get; init; }
    public decimal GuardAmount { get; init; }
    public OperationsAnalyticsRankingRoom[] Rooms { get; init; } = [];
}
