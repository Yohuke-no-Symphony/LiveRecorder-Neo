using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>验证运营场次索引保留完整去重身份、精确分日、财务口径和受限弹幕定位。</summary>
public sealed class OperationsAnalyticsIndexTests
{
    /// <summary>按精确投影时间跨日，保留普通弹幕原始来源和序号，排除同传、在线样本和右边界。</summary>
    [Fact]
    public async Task UsesExactLocalMidnightAndRetainsOriginalDanmuLocations()
    {
        var start = new DateTime(2026, 1, 1, 15, 59, 40, DateTimeKind.Utc);
        var source = Source("capture") with { OffsetMs = -1000, FromMs = 1000 };
        var input = Input(source) with { StartedAtUtc = start, DurationMs = 45000, TimeZone = "Asia/Shanghai" };
        RecordedEventEnvelope[] events =
        [
            Danmu("duplicate", 21001, 8),
            Danmu("duplicate", 20999, 13),
            Danmu("at-midnight", 21000, 15),
            Danmu("later-message", 23000, 16),
            Danmu("translation", 23000, 17, "62", "EN: hello"),
            Danmu("at-exclusive-boundary", 46000, 18, "84"),
            new() { EventId = "gap", Kind = "Gap", OffsetMs = 23100 },
            new() { EventId = "online", Kind = "Raw", Command = "ONLINE_RANK_COUNT", OffsetMs = 29000 }
        ];

        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(input, (_, token) => ReadAsync(events, token));

        Assert.Equal(input.Fingerprint, index.Fingerprint);
        Assert.Equal(1, index.CoverageGaps);
        Assert.Collection(index.Rows,
            yesterday =>
            {
                Assert.Equal(new DateOnly(2026, 1, 1), yesterday.Date);
                Assert.Equal("1", yesterday.UserId);
                Assert.Equal(1L, yesterday.DanmuCount);
                Assert.Equal(start.AddMilliseconds(19999), yesterday.FirstInteractionAtUtc);
                Assert.Equal(1L, yesterday.InteractionsByHour[23]);
                var sample = Assert.Single(yesterday.DanmuSamples);
                Assert.Equal("capture", sample.SourceId);
                Assert.Equal(13, sample.Sequence);
                Assert.Equal(20999, sample.SourceOffsetMs);
                Assert.Equal(23, sample.LocalHour);
            },
            today =>
            {
                Assert.Equal(new DateOnly(2026, 1, 2), today.Date);
                Assert.Equal("1", today.UserId);
                Assert.Equal(2L, today.DanmuCount);
                Assert.Equal(start.AddMilliseconds(20000), today.FirstInteractionAtUtc);
                Assert.Equal(2L, today.InteractionsByHour[0]);
                var sample = Assert.Single(today.DanmuSamples);
                Assert.Equal(15, sample.Sequence);
                Assert.Equal(start.AddMilliseconds(20000), sample.OccurredAtUtc);
            });
        var stored = JsonSerializer.Serialize(index);
        Assert.DoesNotContain("private text", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("private username", stored, StringComparison.Ordinal);
    }

    /// <summary>跨来源裁切、连击、重复支付、报价与未知金额的总额可与单场分析对账。</summary>
    [Fact]
    public async Task FinancialFactsReconcileWithTheSharedSessionProjection()
    {
        var input = Input(
            Source("cut") with { OffsetMs = -30000, FromMs = 30000, ToMs = 60000 },
            Source("continued") with { OffsetMs = 30000, ToMs = 60000 });
        var before = AnalyticsFinancialTests.Gift("before", "gift", 10, combo: "combo", cumulative: 4);
        before.OffsetMs = 20000;
        var selected = AnalyticsFinancialTests.Gift("selected", "gift", 10, combo: "combo", cumulative: 6);
        selected.OffsetMs = 40000;
        var quote = AnalyticsFinancialTests.Guard("guard", "ProtocolQuote", 198);
        quote.OffsetMs = 45000;
        var paid = AnalyticsFinancialTests.Guard("guard", "ProtocolPaid", 138);
        paid.OffsetMs = 5000;
        var unknown = AnalyticsFinancialTests.Gift("unknown", "gift", 0);
        unknown.OffsetMs = 7000;
        unknown.Amount = null;
        unknown.PriceSource = "Unknown";
        var events = new Dictionary<string, RecordedEventEnvelope[]>(StringComparer.Ordinal)
        {
            ["cut"] = [selected, before, quote, Payment("duplicate", "1", 50000, 30)],
            ["continued"] =
            [
                paid, unknown, Payment("duplicate", "1", 1000, 30), Payment("anonymous", "0", 3000, 2),
                new() { EventId = "red-known", Kind = "RedPocket", UserId = "1", OffsetMs = 10000, Amount = 75, PriceSource = "ProtocolPaid" },
                new() { EventId = "red-unknown", Kind = "RedPocket", UserId = "1", OffsetMs = 12000 }
            ]
        };
        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(input, (source, token) => ReadAsync(events[source.Id], token));
        var current = (await new AnalyticsProjectionEngine().BuildAsync(input.Sources.Select(source => new AnalyticsProjectionSource
        {
            OffsetMs = source.OffsetMs, FromMs = source.FromMs, ToMs = source.ToMs, ReadAsync = token => ReadAsync(events[source.Id], token)
        }).ToArray(), new()
        {
            FixedEndMs = input.DurationMs, TranslationPattern = TranslationDanmuPattern.Create(input.TranslationPattern)
        })).Report;

        Assert.Equal(190m, current.ObservedAmount);
        Assert.Equal(current.ObservedAmount, index.Rows.Sum(row => row.ObservedAmount));
        Assert.Equal(current.GoldGiftValue, index.Rows.Sum(row => row.GoldGiftValue));
        Assert.Equal(current.ProtocolPaidAmount, index.Rows.Sum(row => row.ProtocolPaidAmount));
        Assert.Equal(current.QuotedAmount, index.Rows.Sum(row => row.QuotedAmount));
        Assert.Equal(current.UnknownAmountCount, index.Rows.Sum(row => row.UnknownAmountCount));
        Assert.Equal(current.UnknownGiftQuantity, index.Rows.Sum(row => row.UnknownGiftQuantity));
        Assert.Equal(current.GiftQuantity, index.Rows.Sum(row => row.GiftQuantity));
        Assert.Equal(current.GuardCount, index.Rows.Sum(row => row.GuardCount));
        Assert.Equal(current.Categories.Single(category => category.Kind == "Guard").Quantity, index.Rows.Sum(row => row.GuardQuantity));
        Assert.Equal(current.SuperChatCount, index.Rows.Sum(row => row.SuperChatCount));
        Assert.Equal(current.RedPocketCount, index.Rows.Sum(row => row.RedPocketCount));
        var audience = Assert.Single(index.Rows, row => row.UserId == "1");
        Assert.Equal(188m, audience.ObservedAmount);
        Assert.Equal(75m, audience.KnownRedPocketAmount);
        Assert.Equal(1L, audience.UnknownRedPocketAmountCount);
        Assert.Equal(input.StartedAtUtc.AddSeconds(10), audience.FirstRevenueAtUtc);
        Assert.Equal(2m, Assert.Single(index.Rows, row => row.UserId is null).ObservedAmount);
    }

    /// <summary>同名账号按真正的 B 站 UID 区分，保留排行榜上限之外的账号。</summary>
    [Fact]
    public async Task EveryObservedUidIsIndexedRegardlessOfRankOrDisplayName()
    {
        var events = Enumerable.Range(1, 150)
            .Select(id => Danmu("message:" + id.ToString(CultureInfo.InvariantCulture), 1000, id, id.ToString(CultureInfo.InvariantCulture)))
            .Append(Danmu("known-uid-another-message", 2000, 151, "0001"))
            .Append(Danmu("unknown-uid", 3000, 152, "0"))
            .Append(Danmu("invalid-uid", 4000, 153, "invalid"));

        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(Input(Source("all")), (_, token) => ReadAsync(events, token));

        Assert.Equal(150, index.Rows.Count(row => row.UserId is not null));
        Assert.Equal(2L, Assert.Single(index.Rows, row => row.UserId == "1").DanmuCount);
        Assert.Equal(2L, Assert.Single(index.Rows, row => row.UserId is null).DanmuCount);
    }

    /// <summary>覆盖信息区分缺档、空档与裁切后完全落在播放范围外的来源。</summary>
    [Fact]
    public async Task ReportsOnlyMissingSourcesThatCoverTheSession()
    {
        var input = Input(Source("missing") with { IsAvailable = false, Length = 0 },
            Source("empty") with { Length = 0 }, Source("outside") with { OffsetMs = 90000, IsAvailable = false, Length = 0 });

        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(input,
            (_, _) => throw new InvalidOperationException("No source has bytes to read."));

        Assert.Equal(2, index.SourceCount);
        Assert.Equal(1, index.MissingSourceCount);
        Assert.Empty(index.Rows);
    }

    private static OperationsAnalyticsInput Input(params OperationsAnalyticsSource[] sources) => new()
    {
        SessionId = "session", RoomId = 42, StreamerId = "host", Fingerprint = "fixed",
        StartedAtUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), DurationMs = 90000,
        TranslationPattern = "^EN:", Sources = sources
    };

    private static OperationsAnalyticsSource Source(string id) => new() { Id = id, IsAvailable = true, Length = 1 };

    private static RecordedEventEnvelope Danmu(string id, double offset, long sequence, string uid = "1", string text = "private text") =>
        new() { Kind = "Danmu", EventId = id, Sequence = sequence, UserId = uid, UserName = "private username", Text = text, OffsetMs = offset };

    private static RecordedEventEnvelope Payment(string id, string uid, double offset, decimal price) =>
        new() { Kind = "SuperChat", EventId = id, UserId = uid, OffsetMs = offset, Amount = price, PriceSource = "ProtocolPaid" };

    private static async IAsyncEnumerable<RecordedEventEnvelope> ReadAsync(IEnumerable<RecordedEventEnvelope> events,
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
