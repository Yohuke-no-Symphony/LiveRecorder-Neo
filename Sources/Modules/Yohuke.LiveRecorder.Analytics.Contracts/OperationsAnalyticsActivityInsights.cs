namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>所选报表范围内的发言活跃度、短时跨房、连续互动及付费分组。</summary>
public sealed record OperationsAnalyticsActivityInsights
{
    public OperationsAnalyticsDistribution[] ActiveDays { get; init; } = [];
    public OperationsAnalyticsDistribution[] ActiveSessions { get; init; } = [];
    public OperationsAnalyticsRevisit Revisit { get; init; } = new();
    public OperationsAnalyticsOverlap[] CrossRoomOverlaps { get; init; } = [];
    public OperationsAnalyticsRoomActivity[] Rooms { get; init; } = [];
    public OperationsAnalyticsContinuousBucket[] Continuous { get; init; } = [];
    public OperationsAnalyticsPaymentCohort[] StickinessPayments { get; init; } = [];
    public OperationsAnalyticsPaymentCohort[] CrossRoomPayments { get; init; } = [];
}
