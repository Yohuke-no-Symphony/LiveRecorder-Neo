namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>生成报表时固定的统计口径与初始显示参数。</summary>
public sealed record OperationsAnalyticsParameters
{
    public const int DEFAULT_PAYING_ROOM_COUNT_LIMIT = 4;
    public const int MAX_GROUP_DANMU_SAMPLES = 96;
    public const int MAX_USER_DANMU_SAMPLES = 24;

    public int OperatingDayStartMinute { get; init; } = 6 * 60;
    public int CrossRoomWindowMinutes { get; init; } = 5;
    public int ContinuousGapMinutes { get; init; } = 30;
    public int RevisitDays { get; init; } = 7;
    public int PayingRoomCountLimit { get; init; } = DEFAULT_PAYING_ROOM_COUNT_LIMIT;
    public int GroupDanmuSampleLimit { get; init; } = MAX_GROUP_DANMU_SAMPLES;
    public int UserDanmuSampleLimit { get; init; } = MAX_USER_DANMU_SAMPLES;
    public OperationsAnalyticsRankingQuery InitialRanking { get; init; } = new();
}
