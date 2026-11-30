namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个指标的样本量及最近秩分位数。</summary>
public sealed record OperationsAnalyticsRankPercentiles(string Metric, int SampleSize, decimal? P95, decimal? P75, decimal? P50, decimal? P30);
