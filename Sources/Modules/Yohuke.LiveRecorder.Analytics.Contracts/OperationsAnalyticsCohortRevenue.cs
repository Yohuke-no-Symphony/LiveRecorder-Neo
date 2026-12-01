namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个分组内某类付费的人数与观测流水。</summary>
public sealed record OperationsAnalyticsCohortRevenue(long PayingUsers, decimal ObservedAmount);
