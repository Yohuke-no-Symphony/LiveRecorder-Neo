namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>报表整体排名的排序口径、阈值与分页。</summary>
public sealed record OperationsAnalyticsRankingQuery
{
    public const string REVENUE = "Revenue";
    public const string INTERACTIONS = "Interactions";
    public const string ROOMS = "Rooms";
    public const string SUPER_CHAT = "SuperChat";
    public const string GIFTS = "Gifts";
    public const string GUARD = "Guard";

    public string RankBy { get; init; } = REVENUE;
    public int Page { get; init; } = 1;
    public int? MaxRank { get; init; }
    public decimal? MinRevenue { get; init; }
    public decimal? MinRevenueShare { get; init; }
    public long? MinInteractions { get; init; }
    public string? RoomId { get; init; }
}
