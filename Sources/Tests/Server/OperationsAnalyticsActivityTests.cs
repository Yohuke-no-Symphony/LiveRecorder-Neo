using System.Runtime.CompilerServices;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>用真实索引投影验证运营日、短时跨房、连续互动与付费分组。</summary>
public sealed class OperationsAnalyticsActivityTests
{
    private static DateOnly FirstDay { get; } = new(2026, 1, 1);
    private static TimeZoneInfo Zone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    /// <summary>将连续到次日 02:00 的互动和付费归到同一个运营日，并在跨房窗口上保留毫秒边界。</summary>
    [Fact]
    public async Task AggregatesAnEveningAcrossMidnightAndDoesNotIncludeLaterOperatingDays()
    {
        var firstStart = LocalUtc(FirstDay, 20, 0);
        var secondStart = LocalUtc(FirstDay.AddDays(1), 0, 5);
        var firstRoom = await IndexAsync("first", 1, firstStart, TimeSpan.FromMinutes(241), [
            .. Enumerable.Range(0, 9).Select(index => Danmu(index + 1, "1", TimeSpan.FromMinutes(index * 30))),
            Danmu(10, "2", TimeSpan.FromHours(4)),
            Danmu(11, "4", TimeSpan.FromHours(4))
        ]);
        var secondRoom = await IndexAsync("second", 2, secondStart, TimeSpan.FromHours(7), [
            .. new[] { 0, 30, 60, 90, 115 }.Select((offset, index) => Danmu(index + 1, "1", TimeSpan.FromMinutes(offset))),
            Danmu(6, "2", TimeSpan.FromMilliseconds(1)),
            Payment("sc", "1", "SuperChat", 12, TimeSpan.FromMinutes(116)),
            Payment("gift", "2", "Gift", 5, TimeSpan.FromMinutes(116)),
            Payment("guard", "3", "Guard", 21, TimeSpan.FromMinutes(116)),
            Payment("right-boundary", "1", "SuperChat", 100, TimeSpan.FromMinutes(355))
        ]);

        var result = await ReportAsync(FirstDay, FirstDay, [secondRoom, firstRoom]);

        var day = Assert.Single(result.Report.Days);
        Assert.Equal(FirstDay, day.Date);
        Assert.Equal(38m, day.Metrics.ObservedAmount);
        Assert.Equal(38m, result.Report.Totals.ObservedAmount);
        Assert.Equal(17L, day.Metrics.DanmuCount);
        Assert.Equal(20L, result.Report.InteractionsByHour.Values.Sum());
        var activity = Assert.IsType<OperationsAnalyticsActivityInsights>(result.Report.ActivityInsights);
        Assert.Equal(new OperationsAnalyticsOverlap { RoomId = "1", OtherRoomId = "2", Users = 1 }, Assert.Single(activity.CrossRoomOverlaps));
        Assert.Equal(new OperationsAnalyticsContinuousBucket(240, null, 1, 1), activity.Continuous[^1]);
        Assert.Equal(new OperationsAnalyticsCohortRevenue(1, 12), activity.CrossRoomPayments.Single(group => group.Key == "ShortWindow").SuperChat);
        Assert.Equal(new OperationsAnalyticsCohortRevenue(1, 5), activity.CrossRoomPayments.Single(group => group.Key == "MultiRoom").Gift);
        Assert.Equal(new OperationsAnalyticsCohortRevenue(1, 21), activity.CrossRoomPayments.Single(group => group.Key == "NoDanmu").Guard);
        Assert.Equal(activity.CrossRoomPayments.Sum(group => group.Users), result.Report.Totals.InteractionUsers);
        Assert.Equal(activity.StickinessPayments.Sum(group => group.Users), result.Report.Totals.InteractionUsers);
        Assert.Equal(new OperationsAnalyticsRevisit(), activity.Revisit);

        var user = result.Users.Single(user => user.Detail.Uid == "1");
        var userActivity = Assert.IsType<OperationsAnalyticsUserActivity>(user.Detail.Activity);
        Assert.Equal(1, userActivity.ActiveDays);
        Assert.Equal(2, userActivity.ActiveSessions);
        Assert.Equal(1L, userActivity.ContinuousSegments);
        Assert.Equal(TimeSpan.FromHours(6).TotalMilliseconds, userActivity.LongestContinuousDurationMs);
        var shortWindow = Assert.Single(user.ActivitySamples, sample => sample.Kind == "CrossRoom");
        Assert.Equal(TimeSpan.FromMinutes(5), shortWindow.Last.Sample.OccurredAtUtc - shortWindow.First.Sample.OccurredAtUtc);
        Assert.Equal(0, shortWindow.Last.Sample.LocalHour);
        Assert.Equal("second", shortWindow.Last.SessionId);
        Assert.Equal("capture", shortWindow.Last.Sample.SourceId);
        Assert.Equal(1, shortWindow.Last.Sample.Sequence);
        Assert.Equal(user.ActivitySamples, result.ActivitySamples);
    }

    /// <summary>运营日边界拆连续段，同份报表内跨日发言仍可参与短时跨房。</summary>
    [Fact]
    public async Task SplitsContinuousSegmentsAtTheOperatingDayBoundary()
    {
        var nextDay = FirstDay.AddDays(1);
        var cutoff = LocalUtc(nextDay, 6, 0);
        var firstRoom = await IndexAsync("first", 1, cutoff.AddMinutes(-31), TimeSpan.FromMinutes(40), [
            Danmu(1, "1", TimeSpan.FromMinutes(1) - TimeSpan.FromMilliseconds(1)),
            Danmu(2, "1", TimeSpan.FromMinutes(31) - TimeSpan.FromMilliseconds(1))
        ]);
        var secondRoom = await IndexAsync("second", 2, cutoff, TimeSpan.FromMinutes(31), [
            Danmu(1, "1", TimeSpan.Zero),
            Danmu(2, "1", TimeSpan.FromMinutes(30) + TimeSpan.FromMilliseconds(1))
        ]);

        var result = await ReportAsync(FirstDay, nextDay, [firstRoom, secondRoom]);

        Assert.Equal(new[] { FirstDay, nextDay }, result.Report.Days.Select(day => day.Date));
        var activity = Assert.IsType<OperationsAnalyticsActivityInsights>(result.Report.ActivityInsights);
        Assert.Equal(1, Assert.Single(activity.CrossRoomOverlaps).Users);
        var user = Assert.IsType<OperationsAnalyticsUserActivity>(Assert.Single(result.Users).Detail.Activity);
        Assert.Equal(2, user.ActiveDays);
        Assert.Equal(1, user.ContinuousSegments);
        Assert.Equal(TimeSpan.FromMinutes(30).TotalMilliseconds, user.LongestContinuousDurationMs);
        Assert.Equal(1, activity.Continuous.Single(bucket => bucket.MinMinutes == 30).Segments);
    }

    /// <summary>回访只使用已完整观察的日期，单房和多房仍按现有全部互动来划分。</summary>
    [Fact]
    public async Task OnlyCountsFullyObservedRevisitWindowsAndKeepsExistingRoomCohorts()
    {
        var lastDay = FirstDay.AddDays(2);
        var firstStart = LocalUtc(FirstDay, 8, 0);
        var firstRoom = await IndexAsync("first", 1, firstStart, TimeSpan.FromDays(3), [
            Danmu(1, "1", TimeSpan.Zero),
            Danmu(2, "2", TimeSpan.Zero),
            Danmu(3, "3", TimeSpan.FromDays(1)),
            Danmu(4, "1", TimeSpan.FromDays(2)),
            Danmu(5, "3", TimeSpan.FromDays(2))
        ]);
        var otherRoom = await IndexAsync("other", 2, firstStart, TimeSpan.FromHours(3), [
            Payment("sc", "2", "SuperChat", 10, TimeSpan.FromMinutes(1))
        ]);
        var parameters = new OperationsAnalyticsParameters { RevisitDays = 2 };
        var fullyObserved = await ReportAsync(FirstDay, lastDay, [firstRoom, otherRoom], parameters, LocalUtc(lastDay.AddDays(1), 6, 0));
        var inProgress = await ReportAsync(FirstDay, lastDay, [firstRoom, otherRoom], parameters, LocalUtc(lastDay, 10, 0));

        var activity = Assert.IsType<OperationsAnalyticsActivityInsights>(fullyObserved.Report.ActivityInsights);
        Assert.Equal(new OperationsAnalyticsRevisit(2, 1), activity.Revisit);
        var room = activity.Rooms.Single(room => room.RoomId == "1");
        Assert.Equal(new OperationsAnalyticsActivityCohort(2, 4, 2, new(1, 1)), room.SingleRoom);
        Assert.Equal(new OperationsAnalyticsActivityCohort(1, 1, 1, new(1, 0)), room.MultiRoom);
        Assert.Equal(new OperationsAnalyticsRevisit(), Assert.IsType<OperationsAnalyticsActivityInsights>(inProgress.Report.ActivityInsights).Revisit);
    }

    /// <summary>个人报表按运营日汇总目标 UID，同时保留所选归档的覆盖范围。</summary>
    [Fact]
    public async Task BuildsOneUsersMetricsAndEvidenceAcrossOperatingDays()
    {
        const string UID = "9223372036854775807";
        var nextDay = FirstDay.AddDays(1);
        var dayStart = LocalUtc(nextDay, 6, 0);
        var minute = TimeSpan.FromMinutes(1);
        var first = await IndexAsync("first", 1, dayStart.AddMinutes(-2), TimeSpan.FromMinutes(3), [
            Danmu(1, UID, minute), Danmu(2, "7", minute),
            Payment("selected-sc", UID, "SuperChat", 12, minute),
            Payment("another-sc", "7", "SuperChat", 80, minute)
        ]);
        var second = await IndexAsync("second", 2, dayStart, TimeSpan.FromDays(1) + minute, [
            Danmu(1, UID, TimeSpan.Zero), Payment("anonymous-gift", null, "Gift", 9, TimeSpan.Zero),
            Payment("selected-gift", UID, "Gift", 3, minute),
            Payment("outside", UID, "SuperChat", 99, TimeSpan.FromDays(1))
        ]);

        var result = await ReportAsync(FirstDay, nextDay, [first, second], uid: UID);

        Assert.Equal(UID, result.Report.Query.Uid);
        Assert.Equal(2, result.Report.Coverage.IndexedSessions);
        Assert.Equal(2, result.Report.Coverage.SourceCount);
        Assert.Equal(new[] { (FirstDay, 1L, 12m), (nextDay, 1L, 3m) },
            result.Report.Days.Select(day => (day.Date, day.Metrics.DanmuCount, day.Metrics.ObservedAmount)));
        Assert.Equal(15m, result.Report.Totals.ObservedAmount);
        Assert.Equal(4L, result.Report.InteractionsByHour.Values.Sum());
        var user = Assert.Single(result.Users);
        Assert.Equal(UID, user.Detail.Uid);
        Assert.Equal(new[] { ("1", 12m), ("2", 3m) }, user.Detail.Rooms.Select(room => (room.RoomId, room.Metrics.ObservedAmount)));
        Assert.NotEmpty(user.Evidence);
        Assert.All(user.Evidence, evidence => Assert.Equal(UID, evidence.UserId));
        var activity = Assert.IsType<OperationsAnalyticsUserActivity>(user.Detail.Activity);
        Assert.Equal(2, activity.ActiveDays);
        Assert.Equal(2, activity.ActiveSessions);
        Assert.True(activity.HasShortRoomOverlap);
        Assert.Empty(result.Combinations);
    }

    /// <summary>索引有其他用户时，仍可发布该 UID 的空快照及归档覆盖。</summary>
    [Fact]
    public async Task KeepsTheArchiveCoverageWhenTheSelectedUserHasNoRecords()
    {
        var start = LocalUtc(FirstDay, 12, 0);
        var index = await IndexAsync("other-user", 1, start, TimeSpan.FromMinutes(2), [
            Danmu(1, "7", TimeSpan.Zero), Payment("another-sc", "7", "SuperChat", 80, TimeSpan.FromMinutes(1))
        ]);

        var result = await ReportAsync(FirstDay, FirstDay, [index], uid: "8");

        Assert.Equal("8", result.Report.Query.Uid);
        Assert.Equal(1, result.Report.Coverage.IndexedSessions);
        Assert.Equal(1, result.Report.Coverage.SourceCount);
        Assert.Equal(0L, result.Report.Totals.InteractionUsers);
        Assert.Equal(0m, result.Report.Totals.ObservedAmount);
        Assert.Empty(result.Report.Days);
        Assert.Empty(result.Report.InteractionsByHour);
        Assert.Empty(result.Users);
    }

    private static async Task<OperationsAnalyticsReportData> ReportAsync(DateOnly start, DateOnly end, OperationsAnalyticsIndex[] indexes,
        OperationsAnalyticsParameters? parameters = null, DateTime? asOfUtc = null, string? uid = null)
    {
        var rooms = indexes.Select(index => index.RoomId).Distinct().Select(id => new OperationsAnalyticsRoom { Id = id.ToString() }).ToArray();
        var query = new OperationsAnalyticsQuery
        {
            StartDate = start, EndDate = end, RoomIds = rooms.Select(room => room.Id).ToArray(),
            Parameters = parameters ?? new(), Uid = uid
        };
        var range = OperationsAnalyticsCalendar.RangeUtc(query, Zone);
        var sourceIndex = indexes.ToDictionary(index => index.SessionId, StringComparer.Ordinal);
        var input = new OperationsAnalyticsReportInput
        {
            Query = query, Rooms = rooms, TimeZone = Zone.Id, FromUtc = range.FromUtc, ToUtc = range.ToUtc, AsOfUtc = asOfUtc,
            Coverage = new() { SelectedSessions = indexes.Length, IndexedSessions = indexes.Length },
            Sources = indexes.Select(index => new OperationsAnalyticsReportSource
            {
                Id = index.SessionId, SessionId = index.SessionId, Fingerprint = index.Fingerprint, StartedAtUtc = index.StartedAtUtc
            }).ToArray()
        };
        return await new OperationsAnalyticsReportBuilder().BuildAsync(input, (source, _) => Task.FromResult(sourceIndex[source.SessionId]));
    }

    private static Task<OperationsAnalyticsIndex> IndexAsync(string id, long roomId, DateTime start, TimeSpan duration,
        RecordedEventEnvelope[] events) => new OperationsAnalyticsIndexBuilder().BuildAsync(new()
        {
            SessionId = id, RoomId = roomId, StartedAtUtc = start, DurationMs = duration.TotalMilliseconds, Fingerprint = id, TimeZone = Zone.Id,
            TranslationPattern = "^EN:",
            Sources = [new() { Id = "capture", Length = 1, IsAvailable = true }]
        }, (_, cancellationToken) => ReadAsync(events, cancellationToken));

    private static RecordedEventEnvelope Danmu(long sequence, string uid, TimeSpan offset) => new()
    {
        Kind = "Danmu", EventId = "danmu:" + sequence, Sequence = sequence, UserId = uid, OffsetMs = offset.TotalMilliseconds, Text = "hello"
    };

    private static RecordedEventEnvelope Payment(string id, string? uid, string kind, decimal amount, TimeSpan offset) => new()
    {
        Kind = kind, EventId = id, TransactionId = id, UserId = uid ?? "", Amount = amount, OffsetMs = offset.TotalMilliseconds,
        Quantity = 1, PriceSource = kind == "Gift" ? "ProtocolGold" : "ProtocolPaid", CoinType = kind == "Gift" ? "Gold" : null
    };

    private static DateTime LocalUtc(DateOnly date, int hour, int minute) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(new(hour, minute)), Zone);

    private static async IAsyncEnumerable<RecordedEventEnvelope> ReadAsync(RecordedEventEnvelope[] events,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        foreach (var item in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }
}
