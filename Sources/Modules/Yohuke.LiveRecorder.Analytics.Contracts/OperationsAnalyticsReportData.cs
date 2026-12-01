namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>节点生成的分区报表成品及私有证据定位。</summary>
public sealed record OperationsAnalyticsReportData
{
    public OperationsAnalyticsReport Report { get; init; } = new();
    public OperationsAnalyticsCombination[] Combinations { get; init; } = [];
    public OperationsAnalyticsUserArtifact[] Users { get; init; } = [];
    public OperationsAnalyticsEvidenceReference[] Evidence { get; init; } = [];
    public OperationsAnalyticsActivitySample[] ActivitySamples { get; init; } = [];
}
