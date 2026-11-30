namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>从受众组经过直播间流向一种付款类别的观测金额。</summary>
public sealed record OperationsAnalyticsRevenueFlow
{
    public string Cohort { get; init; } = "";
    public string RoomId { get; init; } = "";
    public string Kind { get; init; } = "";
    public decimal Amount { get; init; }
}
