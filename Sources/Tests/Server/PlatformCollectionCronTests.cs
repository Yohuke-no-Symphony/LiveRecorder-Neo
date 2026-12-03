using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>校验共享采集 Cron 格式、旧配置及本地时间转换。</summary>
public sealed class PlatformCollectionCronTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("* * * * *", true)]
    [InlineData(" \t*/15 09-17 1,15 1-3 0,7 \t", true)]
    [InlineData("5/15 * * * *", true)]
    [InlineData("*/59 */23 */31 */12 */7", true)]
    [InlineData("5-5 * * * *", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("0 9 * *", false)]
    [InlineData("0 0 9 * * *", false)]
    [InlineData("0 17-9 * * *", false)]
    [InlineData("50-10/5 * * * *", false)]
    [InlineData("0 9 * * 7-0", false)]
    [InlineData("000 * * * *", false)]
    [InlineData("60 0 * * *", false)]
    [InlineData("0 24 * * *", false)]
    [InlineData("0 0 0 * *", false)]
    [InlineData("0 0 * 13 *", false)]
    [InlineData("0 0 * * 8", false)]
    [InlineData("*/0 0 * * *", false)]
    [InlineData("*/60 0 * * *", false)]
    [InlineData("0 */24 * * *", false)]
    [InlineData("0 0 */32 * *", false)]
    [InlineData("0 0 * */13 *", false)]
    [InlineData("0 0 * * */8", false)]
    [InlineData("*,1 0 * * *", false)]
    [InlineData("*/5,30 0 * * *", false)]
    [InlineData("0 9 * * MON", false)]
    [InlineData("0 9 L * *", false)]
    [InlineData("0 9 * * ?", false)]
    [InlineData("@daily", false)]
    [InlineData("０ 9 * * *", false)]
    [InlineData("0 9 * *\n*", false)]
    public void AcceptsOnlySupportedFiveFieldExpressions(string? expression, bool expected)
    {
        Assert.Equal(expected, PlatformCollectionCron.IsValid(expression));
    }

    [Fact]
    public void EnforcesRawExpressionLengthLimit()
    {
        const string EXPRESSION = "0 9 * * *";
        var boundary = EXPRESSION.PadLeft(PlatformCollectionCron.MAX_EXPRESSION_LENGTH);
        Assert.True(PlatformCollectionCron.IsValid(boundary));
        Assert.False(PlatformCollectionCron.IsValid(boundary + " "));
    }

    [Fact]
    public void SettingsValidateEveryCronAndKeepLegacyIntervalDefaults()
    {
        var settings = JsonSerializer.Deserialize<PlatformCollectionSettings>("""{"GuardIntervalHours":12,"GuardRecordingIntervalMinutes":90}""")!;
        Assert.True(settings.IsValid());
        Assert.Equal(12, settings.GuardIntervalHours);
        Assert.Equal(90, settings.GuardRecordingIntervalMinutes);
        Assert.Null(settings.GuardCron);
        Assert.Null(settings.GuardRecordingCron);
        Assert.Null(settings.FollowerCron);
        Assert.Null(settings.VideoCron);

        const string INVALID = "* * *";
        Assert.False((settings with { GuardCron = INVALID }).IsValid());
        Assert.False((settings with { GuardRecordingCron = INVALID }).IsValid());
        Assert.False((settings with { FollowerCron = INVALID }).IsValid());
        Assert.False((settings with { VideoCron = INVALID }).IsValid());

        var cron = settings with
        {
            GuardCron = "0 9 * * *", GuardRecordingCron = "*/15 * * * *",
            FollowerCron = "0 10 * * *", VideoCron = "0 11 * * 1-5"
        };
        Assert.True(cron.IsValid());
        Assert.False((cron with { GuardIntervalHours = 0 }).IsValid());
    }

    [Fact]
    public void MatchesCurrentMinuteAndComputesAStrictlyLaterOccurrenceInTheSiteTimeZone()
    {
        const string EXPRESSION = "15 9 * * *";
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        var occurrence = new DateTime(2026, 12, 3, 1, 15, 0, DateTimeKind.Utc);

        Assert.Equal(occurrence, PlatformCollectionCron.GetNextOccurrenceUtc(EXPRESSION, occurrence.AddSeconds(-1), zone));
        Assert.Equal(occurrence.AddDays(1), PlatformCollectionCron.GetNextOccurrenceUtc(EXPRESSION, occurrence, zone));
        Assert.Equal(occurrence, PlatformCollectionCron.GetCurrentOccurrenceUtc(EXPRESSION, occurrence, zone));
        Assert.Equal(occurrence, PlatformCollectionCron.GetCurrentOccurrenceUtc(EXPRESSION, occurrence.AddSeconds(59), zone));
        Assert.Null(PlatformCollectionCron.GetCurrentOccurrenceUtc(EXPRESSION, occurrence.AddSeconds(-1), zone));
        Assert.Null(PlatformCollectionCron.GetCurrentOccurrenceUtc(EXPRESSION, occurrence.AddMinutes(1), zone));
        Assert.Equal(occurrence.AddHours(24), PlatformCollectionCron.GetNextDueUtc(null, occurrence, zone, TimeSpan.FromHours(24)));
        Assert.Equal(occurrence.AddMinutes(90), PlatformCollectionCron.GetNextDueUtc(null, occurrence, zone, TimeSpan.FromMinutes(90)));
        Assert.Equal(occurrence.AddDays(1), PlatformCollectionCron.GetNextDueUtc(EXPRESSION, occurrence, zone, TimeSpan.FromHours(2)));
    }

    [Fact]
    public void ConstrainsDayAndWeekdayTogetherAndSupportsBothSundayNumbers()
    {
        var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var friday = new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc);

        Assert.Equal(friday, PlatformCollectionCron.GetNextOccurrenceUtc("0 9 13 * 5", start, TimeZoneInfo.Utc));
        Assert.Equal(PlatformCollectionCron.GetNextOccurrenceUtc("0 9 * * 0", start, TimeZoneInfo.Utc),
            PlatformCollectionCron.GetNextOccurrenceUtc("0 9 * * 7", start, TimeZoneInfo.Utc));
        Assert.Null(PlatformCollectionCron.GetNextOccurrenceUtc("0 0 31 2 *", start, TimeZoneInfo.Utc));
    }

    [Fact]
    public void MovesOverSkippedLocalTimeAndRecognizesTheAdjustedMinute()
    {
        const string EXPRESSION = "30 2 * * *";
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var adjusted = new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc);

        Assert.Equal(adjusted, PlatformCollectionCron.GetNextOccurrenceUtc(EXPRESSION, adjusted.AddMinutes(-1), zone));
        Assert.Equal(adjusted, PlatformCollectionCron.GetCurrentOccurrenceUtc(EXPRESSION, adjusted.AddSeconds(20), zone));
        Assert.Null(PlatformCollectionCron.GetCurrentOccurrenceUtc(EXPRESSION, adjusted.AddMinutes(1), zone));
    }

    [Fact]
    public void RunsFixedAmbiguousTimesOnceAndIntervalTimesInBothOffsets()
    {
        const string FIXED_TIME = "30 1 * * *";
        const string RECURRING_TIME = "*/15 1 * * *";
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var first = new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc);
        var second = first.AddHours(1);

        Assert.Equal(first, PlatformCollectionCron.GetNextOccurrenceUtc(FIXED_TIME, first.AddMinutes(-1), zone));
        Assert.Equal(second.AddDays(1), PlatformCollectionCron.GetNextOccurrenceUtc(FIXED_TIME, first, zone));
        Assert.Equal(first, PlatformCollectionCron.GetCurrentOccurrenceUtc(FIXED_TIME, first.AddSeconds(20), zone));
        Assert.Null(PlatformCollectionCron.GetCurrentOccurrenceUtc(FIXED_TIME, second.AddSeconds(20), zone));
        Assert.Equal(first, PlatformCollectionCron.GetCurrentOccurrenceUtc(RECURRING_TIME, first.AddSeconds(20), zone));
        Assert.Equal(second, PlatformCollectionCron.GetCurrentOccurrenceUtc(RECURRING_TIME, second.AddSeconds(20), zone));
    }
}
