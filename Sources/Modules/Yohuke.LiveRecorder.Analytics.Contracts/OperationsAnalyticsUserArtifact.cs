namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>私有成品保存用户汇总及限定数量的弹幕定位。</summary>
public sealed record OperationsAnalyticsUserArtifact
{
    public OperationsAnalyticsUserDetail Detail { get; init; } = new();
    public OperationsAnalyticsEvidenceReference[] Evidence { get; init; } = [];
    public OperationsAnalyticsActivitySample[] ActivitySamples { get; init; } = [];
}
