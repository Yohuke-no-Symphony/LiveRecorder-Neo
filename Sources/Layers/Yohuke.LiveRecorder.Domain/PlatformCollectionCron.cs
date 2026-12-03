using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Cronos;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>按站点本地时间计算平台采集的五段 Cron 时点，以 UTC 作为任务标识。</summary>
public static partial class PlatformCollectionCron
{
    public const int MAX_EXPRESSION_LENGTH = 128;

    /// <summary>未配置时使用既有间隔，表达式须包含分钟、小时、日、月及星期。</summary>
    public static bool IsValid(string? expression) => expression is null || TryParse(expression, out _);

    /// <summary>计算严格晚于指定 UTC 时刻的第一个匹配时点。</summary>
    public static DateTime? GetNextOccurrenceUtc(string expression, DateTime afterUtc, TimeZoneInfo zone) =>
        Parse(expression).GetNextOccurrence(afterUtc, zone);

    /// <summary>返回当前分钟内命中的 UTC 时点，以相同 UTC 时点识别重复轮询。</summary>
    public static DateTime? GetCurrentOccurrenceUtc(string expression, DateTime nowUtc, TimeZoneInfo zone)
    {
        var minute = nowUtc.AddTicks(-(nowUtc.Ticks % TimeSpan.TicksPerMinute));
        var firstMinute = minute == DateTime.MinValue;
        var occurrence = Parse(expression).GetNextOccurrence(firstMinute ? minute : minute.AddTicks(-1), zone, inclusive: firstMinute);
        return occurrence == minute ? occurrence : null;
    }

    /// <summary>按指定的 UTC 锚点取下一次 Cron 时点，未配置时延续现有间隔计算。</summary>
    public static DateTime? GetNextDueUtc(string? expression, DateTime anchorUtc, TimeZoneInfo zone, TimeSpan interval) =>
        expression is null ? anchorUtc + interval : GetNextOccurrenceUtc(expression, anchorUtc, zone);

    private static CronExpression Parse(string expression) =>
        TryParse(expression, out var schedule) ? schedule : throw new ArgumentException("Invalid collection cron.", nameof(expression));

    private static bool TryParse(string expression, [NotNullWhen(true)] out CronExpression? schedule)
    {
        schedule = null;
        return expression.Length is > 0 and <= MAX_EXPRESSION_LENGTH &&
               expression.All(character => char.IsAsciiDigit(character) || character is ' ' or '	' or '*' or ',' or '-' or '/') &&
               CronExpression.TryParse(expression, CronFormat.Standard, out schedule) &&
               Ranges().Matches(expression).All(match => int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) <=
                                                         int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"([0-9]{1,2})-([0-9]{1,2})", RegexOptions.CultureInvariant)]
    private static partial Regex Ranges();
}
