namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>在当前报表内按数据集和匿名房间引用查询统计。</summary>
public sealed record OperationsQuestionAnalyticsQuery
{
    public string DataSet { get; init; } = "";
    public string? Room { get; init; }
    public string? FromDate { get; init; }
    public string? ToDate { get; init; }
    public int Page { get; init; } = 1;
    public IReadOnlyList<string> RequiredRooms { get; init; } = [];
    public int? MinRooms { get; init; }
    public int? MaxRooms { get; init; }
    public decimal? MinRevenue { get; init; }
    public long? MinInteractions { get; init; }
}
