using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>在指定本地日期范围内汇总主播的两类档案。</summary>
public sealed record StreamerArchiveOverview(int Days, string TimeZone, DateOnly StartDate, DateOnly EndDate,
    DateTime FromUtc, DateTime ToUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StreamerArchiveLiveOverview? Live,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StreamerArchivePlatformOverview? Platform);
