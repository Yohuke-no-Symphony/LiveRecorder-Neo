namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>可分析的直播间及服务器本地默认日期。</summary>
public sealed record OperationsAnalyticsRoomsResponse(
    IReadOnlyList<OperationsAnalyticsRoom> Rooms,
    string TimeZone,
    DateOnly DefaultStartDate,
    DateOnly DefaultEndDate)
{
    public OperationsAnalyticsDefaults Defaults { get; init; } = new();
}
