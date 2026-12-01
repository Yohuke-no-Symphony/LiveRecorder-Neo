using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library.LiveMarkers;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.AI.Tests;

[Trait("Category", "Integration")]
public sealed class OperationsAudienceSessionInspectionTests
{
    private const double SESSION_DURATION_MS = 480_000;

    [Fact]
    public async Task HotspotPagesUseTheFrozenOperatingDayAndUidAndRejectAChangedIndex()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var reader = new EventArchiveReader();
        var (inspection, archiveReader, archives, indexes) = Create(fixture, reader);
        var firstSession = await SeedSessionAsync(fixture, 77, token,
            Event("Danmu", 29_999, "42", "午夜前"),
            Event("Danmu", 35_000, "42", "午夜后"),
            Event("Danmu", 60_010, "00042", "发言一"),
            Event("Danmu", 65_000, "43", "发言二"),
            Event("Danmu", 70_000, "44", "发言三"),
            Event("Danmu", 75_000, "42", "发言四"),
            Event("Danmu", 76_000, "999", "T: 同传"),
            Event("Danmu", 360_001, "42", "稍后"));
        var secondSession = await SeedSessionAsync(fixture, 78, token,
            Event("Danmu", 240_001, "50", "另一场第一条"),
            Event("Danmu", 242_000, "51", "另一场第二条"));
        var (first, firstPath) = await PublishIndexAsync(fixture, archives, indexes, reader, firstSession, "0", token);
        var (second, _) = await PublishIndexAsync(fixture, archives, indexes, reader, secondSession, "1", token);
        var date = DateOnly.FromDateTime(firstSession.StartedAtUtc);
        var input = new OperationsAnalyticsReportInput
        {
            TimeZone = "UTC", Fingerprint = "overnight-report",
            Query = new()
            {
                RoomIds = ["77", "78"], StartDate = date, EndDate = date,
                Parameters = new() { OperatingDayStartMinute = 20 * 60 }
            },
            Sources = [first, second]
        };
        var sources = await archiveReader.DescribeAsync(input, Aliases(), token);
        Assert.Equal(2, sources.Count);
        Assert.All(sources, source => Assert.Equal(0, source.FromMs));
        var query = new AiSessionInspectionQuery { Kind = AiSessionInspectionQuery.HOTSPOTS, Limit = 1 };
        await SeedParentAsync(fixture, "group-parent", token);
        await SeedParentAsync(fixture, "personal-parent", token);

        var page = await ReadAsync(query);
        Assert.Null(page.Error);
        Assert.True(File.Exists(Path.Combine(fixture.Workspace.Paths.DataDirectory, "ai", "contexts", "group-parent",
            "session-inspection", "hotspots.json")));
        Assert.Equal(2, page.SourceCount);
        Assert.Equal(2, page.AvailableSourceCount);
        var busiest = Assert.Single(page.Windows);
        Assert.Equal(new AiHotspotWindow("0", 0, 180_000, 60_000, 3, 4), busiest);
        Assert.Equal(1, page.NextCursor);
        var next = await ReadAsync(query with { Cursor = page.NextCursor });
        Assert.Equal(page.Revision, next.Revision);
        Assert.True(await inspection.IsCurrentHotspotRevisionAsync("group-parent", input, sources, null, page.Revision!, token));
        Assert.Equal(new AiHotspotWindow("1", 180_000, 360_000, 240_000, 2, 2), Assert.Single(next.Windows));
        var last = await ReadAsync(query with { Cursor = next.NextCursor });
        Assert.Equal("0", Assert.Single(last.Windows).SourceId);
        Assert.Null(last.NextCursor);
        var baseline = await ReadAsync(query with { SourceId = "0", Baseline = true });
        Assert.Equal(360_000, Assert.Single(baseline.Windows).PeakMs);

        var personal = await inspection.ReadAsync("personal-parent", input, sources, "42", query with { SourceId = "0" }, false, token);
        Assert.Equal(busiest with { PeakMs = 0, ToMs = 120_000, DanmuUsers = 1, DanmuCount = 2 }, Assert.Single(personal.Windows));
        Assert.NotEqual(page.Revision, personal.Revision);
        var unrelated = await inspection.ReadAsync("personal-parent", input, sources, "42", query with { SourceId = "1" }, false, token);
        Assert.Empty(unrelated.Windows);
        Assert.Equal(1, unrelated.AvailableSourceCount);

        var fileTime = File.GetLastWriteTimeUtc(firstPath);
        File.SetLastWriteTimeUtc(firstPath, fileTime.AddSeconds(1));
        Assert.Equal(page.Revision, (await ReadAsync(query)).Revision);
        await File.WriteAllBytesAsync(firstPath, new byte[checked((int)first.Length)], token);
        File.SetLastWriteTimeUtc(firstPath, fileTime.AddSeconds(2));
        var remaining = await ReadAsync(query);
        Assert.Null(remaining.Error);
        Assert.Equal(2, remaining.SourceCount);
        Assert.Equal(1, remaining.AvailableSourceCount);
        Assert.Equal("1", Assert.Single(remaining.Windows).SourceId);
        Assert.NotEqual(page.Revision, remaining.Revision);
        Assert.False(await inspection.IsCurrentHotspotRevisionAsync("group-parent", input, sources, null, page.Revision!, token));
        Assert.True(await inspection.IsCurrentHotspotRevisionAsync("group-parent", input, sources, null, remaining.Revision!, token));
        Assert.Equal(nameof(MessageCode.AI_SOURCE_UNAVAILABLE), (await ReadAsync(query with { SourceId = "0" })).Error);
        Assert.Equal(nameof(MessageCode.REQUEST_INVALID), (await ReadAsync(query with { Cursor = 99 })).Error);
        await inspection.ReadAsync("deleted-parent", input, sources, null, query, false, token);
        Assert.False(Directory.Exists(Path.Combine(fixture.Workspace.Paths.DataDirectory, "ai", "contexts", "deleted-parent")));

        Task<AiSessionInspectionPage> ReadAsync(AiSessionInspectionQuery request) =>
            inspection.ReadAsync("group-parent", input, sources, null, request, false, token);
    }

    [Fact]
    public async Task MetricsAreClippedPagedAndRequireRoomStatisticsPermission()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var reader = new EventArchiveReader();
        var (inspection, archiveReader, archives, _) = Create(fixture, reader);
        var session = await SeedSessionAsync(fixture, 77, token,
            Event("SuperChat", 29_999, "42", "上一日", 100m),
            new()
            {
                Kind = "Raw", Command = "ONLINE_RANK_COUNT", OffsetMs = 30_000, RawJson = """{"data":{"online_count":20}}"""
            },
            Event("Danmu", 30_200, "42", "区间首条"),
            Event("Danmu", 35_000, "43", "另一位发言"),
            Event("SuperChat", 58_000, "43", "其他人的付费", 50m),
            Event("SuperChat", 60_000, "42", "本人付费", 10m),
            Event("SuperChat", 120_999, "42", "最后一毫秒", 5m),
            Event("SuperChat", 121_000, "42", "等于区间终点", 900m));
        var archive = await archives.FindAsync(session.Id, token);
        Assert.NotNull(archive);
        var date = DateOnly.FromDateTime(session.StartedAtUtc.AddMinutes(1));
        var input = new OperationsAnalyticsReportInput
        {
            TimeZone = "UTC", Fingerprint = "midnight-metrics",
            Query = new() { RoomIds = ["77"], StartDate = date, EndDate = date },
            Sources = [new() { Id = "0", SessionId = session.Id, Fingerprint = archive.Input.Fingerprint }]
        };
        var source = Assert.Single(await archiveReader.DescribeAsync(input, Aliases(), token));
        Assert.Equal(30_000, source.FromMs);
        var query = new AiSessionInspectionQuery { Kind = AiSessionInspectionQuery.METRICS, SourceId = "0", FromMs = 30_200, ToMs = 121_000, Limit = 1 };
        await SeedParentAsync(fixture, "metrics-parent", token);

        var forbidden = await ReadAsync(query, allowed: false);
        Assert.Equal(AiSessionInspectionPage.METRICS_FORBIDDEN, forbidden.Error);
        Assert.Empty(forbidden.Buckets);
        Assert.Equal(nameof(MessageCode.REQUEST_INVALID), (await ReadAsync(query with { FromMs = 29_999 })).Error);
        Assert.Equal(nameof(MessageCode.REQUEST_INVALID), (await ReadAsync(query with { ToMs = null })).Error);

        var page = await ReadAsync(query);
        Assert.Null(page.Error);
        Assert.Equal(query.FromMs, page.FromMs);
        Assert.Equal(query.ToMs, page.ToMs);
        Assert.Equal(source.Id, page.SourceId);
        var first = Assert.Single(page.Buckets);
        Assert.Equal(30_200, first.OffsetMs);
        Assert.Equal(29_800, first.DurationMs);
        Assert.Equal(2, first.DanmuUsers);
        Assert.Equal(50m, first.SuperChatAmount);
        Assert.Equal(50m, first.ObservedAmount);
        Assert.Equal(1, first.PayingUsers);
        Assert.Equal(20, first.OnlineAverage);
        Assert.Equal(29_800, first.OnlineObservedMs);
        Assert.Equal(1, first.OnlineCoverageRate);

        Assert.Equal(1, page.NextCursor);
        var next = await ReadAsync(query with { Cursor = page.NextCursor });
        Assert.Equal(page.Revision, next.Revision);
        var second = Assert.Single(next.Buckets);
        Assert.Equal(60_000, second.OffsetMs);
        Assert.Equal(60_000, second.DurationMs);
        Assert.Equal(10m, second.SuperChatAmount);
        Assert.Equal(30_000, second.OnlineObservedMs);
        Assert.Equal(0.5, second.OnlineCoverageRate);
        Assert.Equal(2, next.NextCursor);
        var last = await ReadAsync(query with { Cursor = next.NextCursor });
        Assert.Null(last.NextCursor);
        var final = Assert.Single(last.Buckets);
        Assert.Equal(1_000, final.DurationMs);
        Assert.Equal(5m, final.SuperChatAmount);
        Assert.Equal(0, final.OnlineCoverageRate);
        Assert.Null(final.OnlineAverage);

        var path = Path.Combine(fixture.Workspace.Paths.RecordsDirectory, session.DirectoryPath, "弹幕", "事件.jsonl");
        await File.AppendAllTextAsync(path, "\n", token);
        Assert.Equal(nameof(MessageCode.AI_SOURCE_UNAVAILABLE), (await ReadAsync(query)).Error);

        Task<AiSessionInspectionPage> ReadAsync(AiSessionInspectionQuery request, bool allowed = true) =>
            inspection.ReadAsync("metrics-parent", input, [source], "42", request, allowed, token);
    }

    private static (OperationsAudienceSessionInspection Inspection, OperationsAudienceArchiveReader Reader,
        OperationsAnalyticsArchiveCatalog Archives, OperationsAnalyticsIndexStore Indexes) Create(AiMongoFixture fixture,
        EventArchiveReader reader)
    {
        fixture.Settings.Value.TimeZone = "UTC";
        var paths = fixture.Workspace.Paths;
        var archives = new OperationsAnalyticsArchiveCatalog(fixture.Mongo, paths, fixture.Settings, TimeProvider.System);
        var indexes = new OperationsAnalyticsIndexStore(paths);
        var markers = new SessionLiveMarkerService(fixture.Library, fixture.Settings, paths, fixture.MarkerFiles, new(), fixture.Mongo);
        var archiveReader = new OperationsAudienceArchiveReader(reader, archives, markers, fixture.Settings);
        return (new(archiveReader, archives, indexes, reader, fixture.Mongo, fixture.Settings, paths), archiveReader, archives, indexes);
    }

    private static async Task<BroadcastSession> SeedSessionAsync(AiMongoFixture fixture, long roomId, CancellationToken cancellationToken,
        params RecordedEventEnvelope[] events)
    {
        var session = await fixture.SeedAsync(duration: SESSION_DURATION_MS);
        session.RoomId = roomId;
        session.StartedAtUtc = new DateTime(2026, 1, 15, 23, 59, 30, DateTimeKind.Utc);
        session.EndedAtUtc = session.StartedAtUtc.AddMilliseconds(SESSION_DURATION_MS);
        await fixture.Mongo.Collection<BroadcastSession>("sessions").ReplaceOneAsync(item => item.Id == session.Id, session,
            cancellationToken: cancellationToken);
        await fixture.Workspace.WriteAsync(session.DirectoryPath, events);
        return session;
    }

    private static Task SeedParentAsync(AiMongoFixture fixture, string id, CancellationToken cancellationToken) =>
        fixture.Jobs.InsertOneAsync(new() { Id = id, State = "Running", AudienceCoordinator = true }, cancellationToken: cancellationToken);

    private static async Task<(OperationsAnalyticsReportSource Source, string Path)> PublishIndexAsync(AiMongoFixture fixture,
        OperationsAnalyticsArchiveCatalog archives, OperationsAnalyticsIndexStore indexes, EventArchiveReader reader, BroadcastSession session,
        string id, CancellationToken cancellationToken)
    {
        var archive = await archives.FindAsync(session.Id, cancellationToken);
        Assert.NotNull(archive);
        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(archive.Input,
            (source, token) => reader.EnumerateAsync(archive.SourcePaths[source.Id], token), cancellationToken);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(index, WorkerProtocol.JsonOptions);
        var job = new OperationsAnalyticsJob
        {
            Id = session.Id, SessionId = session.Id, State = "Completed", Attempt = 1, Fingerprint = index.Fingerprint,
            IndexLength = bytes.Length, IndexSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes))
        };
        var path = indexes.IndexPath(job);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        await fixture.Mongo.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).InsertOneAsync(job,
            cancellationToken: cancellationToken);
        return (new() { Id = id, SessionId = session.Id, Fingerprint = index.Fingerprint, Length = job.IndexLength, Sha256 = job.IndexSha256 }, path);
    }

    private static IReadOnlyDictionary<string, string> Aliases() =>
        new Dictionary<string, string> { [77.ToString(CultureInfo.InvariantCulture)] = "直播间 1", ["78"] = "直播间 2" };

    private static RecordedEventEnvelope Event(string kind, double offset, string uid, string text, decimal? amount = null) =>
        new() { Kind = kind, OffsetMs = offset, UserId = uid, Text = text, Amount = amount };
}
