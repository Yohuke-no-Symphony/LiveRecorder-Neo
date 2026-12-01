namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>跨房互动或连续互动的首末发言定位。</summary>
public sealed record OperationsAnalyticsActivitySample(
    string Kind, DateOnly Date, OperationsAnalyticsEvidenceReference First, OperationsAnalyticsEvidenceReference Last);
