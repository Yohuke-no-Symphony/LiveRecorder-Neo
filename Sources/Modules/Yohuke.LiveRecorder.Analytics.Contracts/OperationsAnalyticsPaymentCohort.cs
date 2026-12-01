namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>同一活跃度分组内各类付费的用户数与流水。</summary>
public sealed record OperationsAnalyticsPaymentCohort(
    string Key, long Users, OperationsAnalyticsCohortRevenue SuperChat, OperationsAnalyticsCohortRevenue Gift, OperationsAnalyticsCohortRevenue Guard);
