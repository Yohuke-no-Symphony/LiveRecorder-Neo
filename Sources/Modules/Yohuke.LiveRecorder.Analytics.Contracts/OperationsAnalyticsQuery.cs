namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>要汇总的直播间、运营日区间和报表参数，首尾日期均纳入统计。</summary>
public sealed record OperationsAnalyticsQuery
{
    public IReadOnlyList<string> RoomIds { get; init; } = [];
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    public OperationsAnalyticsParameters? Parameters { get; init; }
}
