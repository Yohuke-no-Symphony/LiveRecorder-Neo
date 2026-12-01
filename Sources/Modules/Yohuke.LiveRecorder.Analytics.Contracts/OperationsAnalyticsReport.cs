namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>按固定范围得出的跨房间汇总。组合明细与用户明细独立分页或查找。</summary>
public sealed record OperationsAnalyticsReport
{
    public const int CURRENT_SCHEMA_VERSION = 2;

    public int SchemaVersion { get; init; } = CURRENT_SCHEMA_VERSION;
    public string ReportId { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public string TimeZone { get; init; } = "UTC";
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public OperationsAnalyticsQuery Query { get; init; } = new();
    public OperationsAnalyticsReportRoom[] Rooms { get; init; } = [];
    public OperationsAnalyticsCoverage Coverage { get; init; } = new();
    public OperationsAnalyticsMetrics Totals { get; init; } = new();
    public long ExclusiveUsers { get; init; }
    public OperationsAnalyticsOverlap[] Overlaps { get; init; } = [];
    public OperationsAnalyticsDistribution[] RoomDistribution { get; init; } = [];
    public OperationsAnalyticsDistribution[] StreamerDistribution { get; init; } = [];
    public OperationsAnalyticsReportDay[] Days { get; init; } = [];
    public OperationsAnalyticsRevenueFlow[] RevenueFlows { get; init; } = [];
    public OperationsAnalyticsFirstFlow[] FirstFlows { get; init; } = [];
    public int CombinationCount { get; init; }
    public Dictionary<int, long> InteractionsByHour { get; init; } = [];
    public OperationsAnalyticsActivityInsights? ActivityInsights { get; init; }
}
