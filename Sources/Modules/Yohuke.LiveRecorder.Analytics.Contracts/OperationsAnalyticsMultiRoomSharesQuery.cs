namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>筛选在指定房间均有互动且满足报表整体阈值的多房用户。</summary>
public sealed record OperationsAnalyticsMultiRoomSharesQuery
{
    public IReadOnlyList<string> RequiredRoomIds { get; init; } = [];
    public int MinRooms { get; init; } = 2;
    public int? MaxRooms { get; init; }
    public decimal? MinRevenue { get; init; }
    public long? MinInteractions { get; init; }
}
