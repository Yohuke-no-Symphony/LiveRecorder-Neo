namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>运营日以站点时区的指定分钟开始，日期范围在 UTC 中按右开区间计算。</summary>
public static class OperationsAnalyticsCalendar
{
    /// <summary>计算所选首尾运营日在站点时区的 UTC 区间。</summary>
    public static (DateTime FromUtc, DateTime ToUtc) RangeUtc(OperationsAnalyticsQuery query, TimeZoneInfo zone)
    {
        var startMinute = query.Parameters?.OperatingDayStartMinute ?? 0;
        return (StartOfDayUtc(query.StartDate, zone, startMinute), StartOfDayUtc(query.EndDate.AddDays(1), zone, startMinute));
    }

    /// <summary>读取冻结的取数区间，兼容只保存了日期的历史报表。</summary>
    public static (DateTime FromUtc, DateTime ToUtc) RangeUtc(OperationsAnalyticsReportInput input) =>
        input.FromUtc is { } from && input.ToUtc is { } to ? (from, to)
            : RangeUtc(input.Query, TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone));

    /// <summary>计算运营日起点。跳过夏令时不存在的时间，重复时刻取较早的一次。</summary>
    public static DateTime StartOfDayUtc(DateOnly date, TimeZoneInfo zone, int operatingDayStartMinute)
    {
        var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(operatingDayStartMinute);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }
        if (zone.IsAmbiguousTime(local))
        {
            return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime;
        }
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>将已知的 UTC 时刻归到它所属的运营日。</summary>
    public static DateOnly GetOperatingDate(DateTime utc, TimeZoneInfo zone, int operatingDayStartMinute)
    {
        utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        return utc >= StartOfDayUtc(date, zone, operatingDayStartMinute) ? date : date.AddDays(-1);
    }
}
