using System.Globalization;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>验证运营报表跨房、跨场、跨日去重及样本隔离。</summary>
public sealed class OperationsAnalyticsReportTests
{
    private static readonly DateOnly FirstDate = new(2026, 4, 10);
    private static readonly DateOnly LastDate = FirstDate.AddDays(1);

    /// <summary>从多场索引重聚合两个主播和四个房间，并核对三种价值流。</summary>
    [Fact]
    public async Task BuildsExactAudienceCombinationsAndReconcilesObservedValue()
    {
        var before = new OperationsAnalyticsIndexRow
        {
            Date = FirstDate.AddDays(-1), UserId = "500", ProtocolPaidAmount = 999
        };
        var after = new OperationsAnalyticsIndexRow
        {
            Date = LastDate.AddDays(1), UserId = "500", ProtocolPaidAmount = 999
        };
        var first = Index("a", 7, before,
            SuperChat(FirstDate, "1", 10, 11),
            Danmu(FirstDate, "2", 12),
            Gift(FirstDate, null, 2.5m, 15),
            Gift(LastDate, "1", 3, 10)) with { SourceCount = 2, MissingSourceCount = 1, CoverageGaps = 2 };
        var second = Index("b", 7, Danmu(FirstDate, "1", 9));
        var third = Index("c", 11,
            new OperationsAnalyticsIndexRow
            {
                Date = FirstDate, UserId = "1", FirstInteractionAtUtc = At(FirstDate, 9), FirstRevenueAtUtc = At(FirstDate, 10),
                GuardCount = 1, GuardQuantity = 3, ProtocolPaidAmount = 100, GuardAmount = 100, InteractionsByHour = { [9] = 1 }
            },
            new OperationsAnalyticsIndexRow
            {
                Date = FirstDate, UserId = "3", FirstInteractionAtUtc = At(FirstDate, 14), GuardCount = 1,
                QuotedAmount = 138, UnknownAmountCount = 1, UnknownGiftQuantity = 2, InteractionsByHour = { [14] = 1 }
            },
            Gift(LastDate, "2", 5, 13),
            new OperationsAnalyticsIndexRow
            {
                Date = LastDate, UserId = "4", FirstInteractionAtUtc = At(LastDate, 16),
                RedPocketCount = 2, KnownRedPocketAmount = 13, UnknownRedPocketAmountCount = 1, InteractionsByHour = { [16] = 2 }
            });
        var fourth = Index("d", 20, SuperChat(LastDate, "1", 5, 13), Gift(LastDate, "3", 7, 13), after);
        var coverage = new OperationsAnalyticsCoverage
        {
            SelectedSessions = 6, IndexedSessions = 4, MissingSessions = 1, FailedSessions = 1
        };

        var data = await BuildAsync([Room("20", "B"), Room("7", "A"), Room("11", "A"), Room("33", "C")],
            [first, second, third, fourth], coverage);

        var report = data.Report;
        Assert.Equal(4L, report.Totals.InteractionUsers);
        Assert.Equal(3L, report.Totals.PayingUsers);
        Assert.Equal(1L, report.ExclusiveUsers);
        Assert.Equal(132.5m, report.Totals.ObservedAmount);
        Assert.Equal(15m, report.Totals.SuperChatAmount);
        Assert.Equal(17.5m, report.Totals.GiftAmount);
        Assert.Equal(100m, report.Totals.GuardAmount);
        Assert.Equal(138m, report.Totals.QuotedAmount);
        Assert.Equal(13m, report.Totals.KnownRedPocketAmount);
        Assert.Equal(1L, report.Totals.UnknownAmountCount);
        Assert.Equal(2L, report.Totals.UnknownGiftQuantity);
        Assert.Equal(1L, report.Totals.UnknownRedPocketAmountCount);

        Assert.Equal(new[] { ("7", 2L, 1L, 0L), ("11", 4L, 2L, 1L), ("20", 2L, 2L, 0L), ("33", 0L, 0L, 0L) },
            report.Rooms.Select(room => (room.RoomId, room.Metrics.InteractionUsers, room.Metrics.PayingUsers, room.ExclusiveUsers)));
        Assert.Equal(new[] { ("7", "11", 2L), ("7", "20", 1L), ("11", "20", 2L) },
            report.Overlaps.Select(pair => (pair.RoomId, pair.OtherRoomId, pair.Users)));
        Assert.Equal(new[] { (1, 1L), (2, 2L), (3, 1L) }, report.RoomDistribution.Select(item => (item.Count, item.Users)));
        Assert.Equal(new[] { (1, 2L), (2, 2L) }, report.StreamerDistribution.Select(item => (item.Count, item.Users)));
        Assert.Equal(4, report.CombinationCount);
        Assert.Equal(4L, data.Combinations.Sum(combination => combination.Users));
        Assert.Equal(130m, data.Combinations.Sum(combination => combination.ObservedAmount));
        Assert.Equal(new[] { "7", "11", "20" },
            Assert.Single(data.Combinations, combination => combination.ObservedAmount == 118m).RoomIds);

        Assert.Equal(report.Totals.ObservedAmount, report.RevenueFlows.Sum(flow => flow.Amount));
        var anonymous = Assert.Single(report.RevenueFlows, flow => flow.Cohort == "Unidentified");
        Assert.Equal(("7", "Gift", 2.5m), (anonymous.RoomId, anonymous.Kind, anonymous.Amount));
        Assert.Equal(new[] { ("7", "11", 2L), ("11", "20", 1L), ("11", null, 1L) },
            report.FirstFlows.Select(flow => (flow.FirstRoomId, flow.RevenueRoomId, flow.Users)));
        Assert.Equal(report.Totals.InteractionUsers, report.FirstFlows.Sum(flow => flow.Users));
        Assert.Equal(new[] { (FirstDate, 3L, 1L, 112.5m), (LastDate, 4L, 3L, 20m) },
            report.Days.Select(day => (day.Date, day.Metrics.InteractionUsers, day.Metrics.PayingUsers, day.Metrics.ObservedAmount)));

        Assert.Equal(coverage with { SourceCount = 5, MissingSourceCount = 1, CoverageGaps = 2 }, report.Coverage);
        var user = Assert.Single(data.Users, row => row.Detail.Uid == "1").Detail;
        Assert.Equal(118m, user.Metrics.ObservedAmount);
        Assert.Equal(1L, user.Metrics.InteractionUsers);
        Assert.Equal(At(FirstDate, 9), user.FirstInteractionAtUtc);
        Assert.Equal(At(FirstDate, 10), user.FirstRevenueAtUtc);
        Assert.Equal(2L, user.InteractionsByHour[9]);
        Assert.Equal(3L, Assert.Single(user.Rooms, room => room.RoomId == "7").InteractionsByHour.Values.Sum());
    }

    /// <summary>单房间保留榜单范围之外的 UID，并区分可识别与匿名贡献。</summary>
    [Fact]
    public async Task BuildsSingleRoomReportWithEveryUid()
    {
        var rows = Enumerable.Range(1, 150)
            .Select(uid => Danmu(FirstDate, uid.ToString(CultureInfo.InvariantCulture), 12))
            .Append(SuperChat(FirstDate, "150", 12, 13))
            .Append(Gift(FirstDate, null, 2, 14)).ToArray();

        var data = await BuildAsync([Room("7", "A")], [Index("a", 7, rows), Index("b", 7, Danmu(LastDate, "150", 11))]);

        Assert.Equal(150L, data.Report.Totals.InteractionUsers);
        Assert.Equal(150L, data.Report.ExclusiveUsers);
        Assert.Equal(1L, data.Report.Totals.PayingUsers);
        Assert.Equal(14m, data.Report.Totals.ObservedAmount);
        Assert.Empty(data.Report.Overlaps);
        var combination = Assert.Single(data.Combinations);
        Assert.Equal(new[] { "7" }, combination.RoomIds);
        Assert.Equal(150L, combination.Users);
        var user = Assert.Single(data.Users, row => row.Detail.Uid == "150").Detail;
        Assert.Equal(2L, user.Metrics.DanmuCount);
        Assert.Equal(12m, user.Metrics.SuperChatAmount);
        Assert.Equal(12m, Assert.Single(data.Report.RevenueFlows, flow => flow.Cohort == "SingleRoom").Amount);
        Assert.Equal(149L, Assert.Single(data.Report.FirstFlows, flow => flow.RevenueRoomId is null).Users);
    }

    /// <summary>空范围保留所选房间与覆盖信息，用户名单为空。</summary>
    [Fact]
    public async Task RetainsCoverageAndRoomScopeWithoutObservationRows()
    {
        var coverage = new OperationsAnalyticsCoverage { SelectedSessions = 1, MissingSessions = 1 };

        var data = await BuildAsync([Room("7", "A")], [], coverage);

        Assert.Equal(coverage, data.Report.Coverage);
        Assert.Equal(0L, Assert.Single(data.Report.Rooms).Metrics.InteractionUsers);
        Assert.Empty(data.Report.Days);
        Assert.Empty(data.Users);
        Assert.Empty(data.Combinations);
        Assert.Empty(data.Evidence);
    }

    /// <summary>界面和 AI 共用固定范围，抽样按房间、日期和时段均衡并限制在目标 UID 内。</summary>
    [Fact]
    public async Task SamplesWithinTheSelectedScopeAndKeepsUserEvidenceIsolated()
    {
        var rows = Enumerable.Range(1, 70).SelectMany(sequence => new[]
        {
            Danmu(FirstDate, "1", sequence % 24, sequence),
            Danmu(LastDate, "2", sequence % 24, sequence + 100)
        }).ToArray();
        var data = await BuildAsync([Room("7", "A"), Room("11", "B")],
            [Index("a", 7, rows), Index("b", 11, rows)]);

        Assert.Equal(2L, data.Report.Totals.InteractionUsers);
        Assert.Equal(96, data.Evidence.Length);
        Assert.NotEqual(data.Evidence[0].RoomId, data.Evidence[1].RoomId);
        Assert.Equal(2, data.Evidence.Select(reference => DateOnly.FromDateTime(reference.Sample.OccurredAtUtc)).Distinct().Count());
        var user = Assert.Single(data.Users, row => row.Detail.Uid == "1");
        Assert.Equal(24, user.Evidence.Length);
        Assert.All(user.Evidence, sample =>
        {
            Assert.Equal("1", sample.UserId);
            Assert.Equal(FirstDate, DateOnly.FromDateTime(sample.Sample.OccurredAtUtc));
        });
        Assert.Equal(2, user.Evidence.Select(reference => reference.RoomId).Distinct().Count());
        Assert.True(user.Evidence.Select(reference => reference.Sample.LocalHour).Distinct().Count() > 1);
    }

    /// <summary>来源的会话、归档版本、时区、架构和所属房间必须匹配固定清单。</summary>
    [Theory]
    [InlineData("session")]
    [InlineData("fingerprint")]
    [InlineData("room")]
    [InlineData("timezone")]
    [InlineData("schema")]
    public async Task RejectsIndexFromAnotherVersionOrScope(string changed)
    {
        var index = Index("a", 7, Danmu(FirstDate, "1", 12));
        var input = Input([Room("7", "A")], [index], new());
        var stale = changed switch
        {
            "session" => index with { SessionId = "b" },
            "fingerprint" => index with { Fingerprint = "different" },
            "room" => index with { RoomId = 11 },
            "timezone" => index with { TimeZone = "Asia/Shanghai" },
            _ => index with { SchemaVersion = 0 }
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => new OperationsAnalyticsReportBuilder()
            .BuildAsync(input, (_, _) => Task.FromResult(stale)));
    }

    private static async Task<OperationsAnalyticsReportData> BuildAsync(OperationsAnalyticsRoom[] rooms, OperationsAnalyticsIndex[] indexes,
        OperationsAnalyticsCoverage? coverage = null)
    {
        var input = Input(rooms, indexes, coverage ?? new() { SelectedSessions = indexes.Length, IndexedSessions = indexes.Length });
        var sources = indexes.ToDictionary(index => index.SessionId, StringComparer.Ordinal);
        return await new OperationsAnalyticsReportBuilder().BuildAsync(input, (source, _) => Task.FromResult(sources[source.SessionId]));
    }

    private static OperationsAnalyticsReportInput Input(OperationsAnalyticsRoom[] rooms, OperationsAnalyticsIndex[] indexes,
        OperationsAnalyticsCoverage coverage) => new()
    {
        ReportId = "report", Fingerprint = "report-version", Rooms = rooms, Coverage = coverage,
        Query = new() { RoomIds = rooms.Select(room => room.Id).ToArray(), StartDate = FirstDate, EndDate = LastDate },
        Sources = indexes.Select(index => new OperationsAnalyticsReportSource
        {
            Id = index.SessionId, SessionId = index.SessionId, Fingerprint = index.Fingerprint
        }).ToArray()
    };

    private static OperationsAnalyticsRoom Room(string id, string streamerId) => new() { Id = id, StreamerId = streamerId };

    private static OperationsAnalyticsIndex Index(string id, long roomId, params OperationsAnalyticsIndexRow[] rows) => new()
    {
        SessionId = id, RoomId = roomId, Fingerprint = "fixed:" + id, SourceCount = 1, Rows = rows
    };

    private static OperationsAnalyticsIndexRow Danmu(DateOnly date, string uid, int hour, long? sequence = null) => new()
    {
        Date = date, UserId = uid, FirstInteractionAtUtc = At(date, hour), DanmuCount = 1, InteractionsByHour = { [hour] = 1 },
        DanmuSamples = sequence is { } number ? [new("source", number, number * 10, At(date, hour), hour)] : []
    };

    private static OperationsAnalyticsIndexRow SuperChat(DateOnly date, string uid, decimal amount, int hour) => new()
    {
        Date = date, UserId = uid, FirstInteractionAtUtc = At(date, hour), FirstRevenueAtUtc = At(date, hour), SuperChatCount = 1,
        ProtocolPaidAmount = amount, SuperChatAmount = amount, InteractionsByHour = { [hour] = 1 }
    };

    private static OperationsAnalyticsIndexRow Gift(DateOnly date, string? uid, decimal amount, int hour) => new()
    {
        Date = date, UserId = uid, FirstInteractionAtUtc = At(date, hour), FirstRevenueAtUtc = At(date, hour), GiftQuantity = 1,
        GoldGiftValue = amount, GiftCount = 1, InteractionsByHour = { [hour] = 1 }
    };

    private static DateTime At(DateOnly date, int hour) => date.ToDateTime(new(hour, 0), DateTimeKind.Utc);
}
