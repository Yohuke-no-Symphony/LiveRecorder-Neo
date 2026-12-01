using Xunit;
using Yohuke.DanmuCore.Services;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Bilibili;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Playback;

namespace Yohuke.LiveRecorder.Tests;

/// <summary>验证大航海原始通知完整归档以及各回看和统计入口使用归并后的购买标识。</summary>
public sealed class GuardPurchaseArchiveTests : IDisposable
{
    private static readonly DateTimeOffset OCCURRED_AT = DateTimeOffset.FromUnixTimeSeconds(1800000000);
    private readonly string root = Path.Combine(Path.GetTempPath(), "recorder-guard-purchase-" + Guid.NewGuid().ToString("N"));
    private string ArchiveDirectory => Path.Combine(root, "session", "弹幕");
    private string ArchivePath => Path.Combine(ArchiveDirectory, "事件.jsonl");

    /// <summary>共享对账只为两种通知添加共同购买标识，原始包和报价/支付信息分别保留。</summary>
    [Fact]
    public void CaptureKeepsBothPacketsAndDistinguishesRealRenewals()
    {
        var reconciler = new BilibiliGuardPurchaseReconciler();
        var quote = Quote(1000, reconciler);
        var paid = Paid(1100, "paid-1", reconciler);
        var other = Paid(1200, "paid-2", reconciler);

        Assert.Equal(PurchaseKey(quote), PurchaseKey(paid));
        Assert.NotEmpty(PurchaseKey(paid));
        Assert.NotEqual(PurchaseKey(paid), PurchaseKey(other));
        Assert.NotEqual(quote.EventId, paid.EventId);
        Assert.Contains("GUARD_BUY", quote.RawJson, StringComparison.Ordinal);
        Assert.Contains("USER_TOAST_MSG_V2", paid.RawJson, StringComparison.Ordinal);
        Assert.Equal("ProtocolQuote", quote.PriceSource);
        Assert.Equal(198m, quote.Amount);
        Assert.Equal("ProtocolPaid", paid.PriceSource);
        Assert.Equal(138m, paid.Amount);
    }

    /// <summary>只有旧报价时返回未付记录，支付通知晚到时用相同购买标识增量返回。</summary>
    [Fact]
    public async Task LegacySnapshotDeltaKeepsTheOriginalPurchaseIdentity()
    {
        var quote = Quote(1000);
        await AppendAsync(quote);
        using var archiveReader = new EventArchiveReader();
        using var snapshots = new SessionEventSnapshotService(archiveReader);
        var detail = Detail();
        var first = (await snapshots.ReadAsync(detail, root, "^译")).Snapshot!;
        var firstQuote = Assert.Single(first.Items);
        Assert.NotEmpty(PurchaseKey(firstQuote));
        Assert.Empty(firstQuote.RawJson);

        var paid = Paid(1100, "paid-1");
        await AppendAsync(paid);
        var archiveBefore = await File.ReadAllTextAsync(ArchivePath);
        var next = (await snapshots.ReadAsync(detail, root, "^译", first.Cursor)).Snapshot!;

        Assert.False(next.Reset);
        var nextPaid = Assert.Single(next.Items);
        Assert.Equal(PurchaseKey(firstQuote), PurchaseKey(nextPaid));
        Assert.Equal(138m, nextPaid.Amount);
        Assert.Empty(nextPaid.RawJson);
        Assert.Equal(archiveBefore, await File.ReadAllTextAsync(ArchivePath));
    }

    /// <summary>回看在存在支付通知时选用支付金额，包括先到且位于较旧归档块的支付通知。</summary>
    [Fact]
    public async Task RecentPlaybackSelectsPaidGuardAcrossArchiveBlocks()
    {
        var events = new List<RecordedEventEnvelope> { Paid(1000, "paid-1") };
        events.AddRange(Enumerable.Range(0, EventIndexBlock.MAX_EVENTS).Select(index =>
            new RecordedEventEnvelope { OffsetMs = 1001 + index, Text = "填充弹幕" }));
        events.Add(Quote(1200));
        await AppendAsync(events.ToArray());
        using var archiveReader = new EventArchiveReader();

        var window = await new SessionEventReader(archiveReader).ReadPlaybackWindowAsync(Detail(), root, 2000, "Guard", 1);

        var item = Assert.Single(window.Items);
        Assert.Equal(138m, item.Amount);
        Assert.Equal("ProtocolPaid", item.PriceSource);
        Assert.Equal(1200, item.OffsetMs);
        Assert.Empty(item.RawJson);
    }

    /// <summary>预取保留延后实付作为后续更新，确认播放时刻的报价不会提前显示支付金额。</summary>
    [Fact]
    public async Task PlaybackDoesNotApplyFutureGuardPaymentsToHistory()
    {
        await AppendAsync(Quote(1000), Paid(1100, "paid-1"));
        using var archiveReader = new EventArchiveReader();
        var reader = new SessionEventReader(archiveReader);

        var window = await reader.ReadPlaybackWindowAsync(Detail(), root, 1050, "Guard", 1);

        Assert.Collection(window.Items,
            quote =>
            {
                Assert.Equal(1000, quote.OffsetMs);
                Assert.Equal("ProtocolQuote", quote.PriceSource);
                Assert.Equal(198m, quote.Amount);
            },
            paid =>
            {
                Assert.Equal(1100, paid.OffsetMs);
                Assert.Equal("ProtocolPaid", paid.PriceSource);
                Assert.Equal(138m, paid.Amount);
            });
        Assert.Equal(PurchaseKey(window.Items[0]), PurchaseKey(window.Items[1]));
        var after = await reader.ReadPlaybackWindowAsync(Detail(), root, 2000, "Guard", 1);
        Assert.Equal(138m, Assert.Single(after.Items).Amount);
    }

    /// <summary>旧归档的时间轴、场次统计和运营索引使用一致购买数，支付保留且归档双行不改写。</summary>
    [Fact]
    public async Task LegacyArchiveReplaysOnePurchaseAndRetainsPriceObservations()
    {
        await AppendAsync(Quote(1000));
        using var timeline = new SessionTimelineService();
        var detail = Detail();
        var before = Assert.Single((await timeline.GetAsync(detail.Session, root, detail.DurationMs)).Markers);
        Assert.Null(before.Amount);
        await AppendAsync(Paid(1100, "paid-1"));

        var marker = Assert.Single((await timeline.GetAsync(detail.Session, root, detail.DurationMs)).Markers);
        Assert.Equal(1, marker.Count);
        Assert.Equal(1L, marker.Quantity);
        Assert.Equal(138m, marker.Amount);

        using var reader = new EventArchiveReader();
        var archive = ArchivePath;
        var report = (await new AnalyticsProjectionEngine().BuildAsync([new()
        {
            ReadAsync = cancellationToken => reader.EnumerateAsync(archive, cancellationToken)
        }], new() { FixedEndMs = detail.DurationMs })).Report;
        Assert.Equal(1, report.GuardCount);
        Assert.Equal(1L, Assert.Single(report.Categories, category => category.Kind == "Guard").Quantity);
        Assert.Equal(138m, report.ProtocolPaidAmount);
        Assert.Equal(198m, report.QuotedAmount);

        var input = new OperationsAnalyticsInput
        {
            SessionId = "session", RoomId = 100, StreamerId = "streamer", TimeZone = "UTC", Fingerprint = "legacy", TranslationPattern = "^译",
            StartedAtUtc = OCCURRED_AT.UtcDateTime, DurationMs = detail.DurationMs, Sources =
            [
                new()
                {
                    Id = "capture", IsAvailable = true, Length = new FileInfo(archive).Length
                }
            ]
        };
        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(input,
            (_, cancellationToken) => reader.EnumerateAsync(archive, cancellationToken));
        var row = Assert.Single(index.Rows);
        Assert.Equal(1L, row.GuardCount);
        Assert.Equal(1L, row.GuardQuantity);
        Assert.Equal(138m, row.ProtocolPaidAmount);
        Assert.Equal(198m, row.QuotedAmount);
        var original = await reader.ReadAsync(ArchiveDirectory, 0, detail.DurationMs, "Guard", null, 10);
        Assert.Equal(2, original.Items.Count);
        Assert.All(original.Items, item => Assert.NotEmpty(item.RawJson));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    private static string PurchaseKey(RecordedEventEnvelope item) => item.Payload?["purchaseIdentity"]?.GetValue<string>() ?? "";

    private static RecordedEventEnvelope Quote(double offsetMs, BilibiliGuardPurchaseReconciler? reconciler = null) =>
        Map("GUARD_BUY", """
            {"cmd":"GUARD_BUY","data":{"uid":42,"username":"测试用户","guard_level":3,"num":1,"start_time":1800000000,"price":198000}}
            """, offsetMs, reconciler);

    private static RecordedEventEnvelope Paid(double offsetMs, string id, BilibiliGuardPurchaseReconciler? reconciler = null) =>
        Map("USER_TOAST_MSG_V2", $$$$"""
            {"cmd":"USER_TOAST_MSG_V2","data":{"msg_id":"{{{{id}}}}","sender_uinfo":{"uid":42,"base":{"name":"测试用户"}},
            "guard_info":{"guard_level":3,"start_time":1800000000},"pay_info":{"num":1,"price":138000},"option":{"source":0}}}
            """, offsetMs, reconciler);

    private static RecordedEventEnvelope Map(string command, string json, double offsetMs, BilibiliGuardPurchaseReconciler? reconciler)
    {
        var packet = new Yohuke.DanmuCore.Apis.Models.Bilibili.BilibiliRawBusinessEvent("100", command, json, OCCURRED_AT.AddMilliseconds(offsetMs));
        var item = Assert.Single(BilibiliEventMapper.Map(packet, reconciler));
        item.OffsetMs = offsetMs;
        return item;
    }

    private static SessionDetail Detail() => new()
    {
        Session = new() { Id = "session", DirectoryPath = "session", ProjectionReady = true },
        DurationMs = 30000
    };

    private async Task AppendAsync(params RecordedEventEnvelope[] items)
    {
        await using var writer = new SessionEventWriter(ArchiveDirectory);
        foreach (var item in items)
        {
            await writer.WriteAsync(item);
        }
    }
}
