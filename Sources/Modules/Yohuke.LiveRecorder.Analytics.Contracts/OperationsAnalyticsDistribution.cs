namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>在指定数量的房间或主播下互动过的去重用户数。</summary>
public sealed record OperationsAnalyticsDistribution
{
    public int Count { get; init; }
    public long Users { get; init; }
}
