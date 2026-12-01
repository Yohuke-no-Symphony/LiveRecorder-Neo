using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>验证可配置运营日与时间区间的统一边界。</summary>
public sealed class OperationsAnalyticsCalendarTests
{
    /// <summary>运营日包含次日凌晨，并支持旧报表的自然日和已冻结的 UTC 区间。</summary>
    [Fact]
    public void KeepsTheEveningAndNextEarlyMorningInOneOperatingDate()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        var day = new DateOnly(2026, 11, 30);
        var query = new OperationsAnalyticsQuery { StartDate = day, EndDate = day, Parameters = new() };
        var range = OperationsAnalyticsCalendar.RangeUtc(query, zone);
        Assert.Equal(Utc(11, 29, 22, 0), range.FromUtc);
        Assert.Equal(Utc(11, 30, 22, 0), range.ToUtc);
        Assert.Equal(day, OperationsAnalyticsCalendar.GetOperatingDate(Utc(11, 30, 12, 0), zone, 360));
        Assert.Equal(day, OperationsAnalyticsCalendar.GetOperatingDate(Utc(11, 30, 18, 0), zone, 360));
        Assert.Equal(day.AddDays(1), OperationsAnalyticsCalendar.GetOperatingDate(range.ToUtc, zone, 360));

        var legacy = new OperationsAnalyticsReportInput { Query = query with { Parameters = null }, TimeZone = zone.Id };
        Assert.Equal(Utc(11, 29, 16, 0), OperationsAnalyticsCalendar.RangeUtc(legacy).FromUtc);
        Assert.Equal(range, OperationsAnalyticsCalendar.RangeUtc(legacy with { FromUtc = range.FromUtc, ToUtc = range.ToUtc }));
    }

    /// <summary>夏令时缺少切分分钟时使用下一有效时刻，重复时刻以先发生的一次为准。</summary>
    [Fact]
    public void ResolvesSkippedAndRepeatedCivilTimes()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var spring = new DateOnly(2026, 3, 8);
        Assert.Equal(Utc(3, 8, 7, 0), OperationsAnalyticsCalendar.StartOfDayUtc(spring, zone, 150));
        var autumn = new DateOnly(2026, 11, 1);
        Assert.Equal(Utc(11, 1, 5, 30), OperationsAnalyticsCalendar.StartOfDayUtc(autumn, zone, 90));
        Assert.Equal(autumn.AddDays(-1), OperationsAnalyticsCalendar.GetOperatingDate(Utc(11, 1, 5, 29), zone, 90));
        Assert.Equal(autumn, OperationsAnalyticsCalendar.GetOperatingDate(Utc(11, 1, 6, 15), zone, 90));
    }

    private static DateTime Utc(int month, int day, int hour, int minute) =>
        new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);
}
