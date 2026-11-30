namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>要汇总的直播间及服务器本地日期区间，首尾日期均纳入统计。</summary>
public sealed record OperationsAnalyticsQuery
{
    public IReadOnlyList<string> RoomIds { get; init; } = [];
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
}
