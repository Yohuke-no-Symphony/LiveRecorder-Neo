using System.Globalization;
using System.Text;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Library.LiveMarkers;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library.LiveMarkers;

namespace Yohuke.LiveRecorder.AI.Tests;

[Trait("Category", "Integration")]
public sealed class OperationsAudienceArchiveReaderTests
{
    [Fact]
    public async Task ArchivePagesPreserveUidScopeAmountsAndReportBoundaries()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var reader = new EventArchiveReader();
        var (archiveReader, archives, _) = Create(fixture, reader);
        var session = await SeedSessionAsync(fixture, timeout.Token);
        await fixture.Workspace.WriteAsync(session.DirectoryPath,
            Event("Danmu", 800, "42", "报表日期以外"),
            Event("Danmu", 1100, "00042", "   原始正文  ❤ "),
            Event("Danmu", 1200, "43", "其他用户"),
            Event("Danmu", 1300, "99", "T: 原始同传"),
            Event("Danmu", 1350, "00042", "T: 本人同传"),
            Event("SuperChat", 1400, "43", "他人的 SC", 205m),
            Event("SuperChat", 1500, "00042", "重复文字的 SC", 30.25m),
            Event("SuperChat", 1600, "42", "重复文字的 SC", 50m),
            Event("SuperChat", 1800, "42", "窗口外的 SC", 10m));
        var input = await ReportAsync(archives, session, timeout.Token);
        var source = Assert.Single(await archiveReader.DescribeAsync(input, Aliases(), timeout.Token));
        Assert.Equal(1000, source.FromMs);
        var query = new AiAudienceArchiveQuery { SourceId = source.Id, Kind = "SuperChat", FromMs = 1000, ToMs = 1800, Limit = 1 };

        var first = await ReadAsync(query);
        Assert.Null(first.Error);
        var firstSc = Assert.Single(first.Items);
        Assert.Equal(30.25m, firstSc.Amount);
        Assert.Equal(source.Id, firstSc.SourceId);
        Assert.Equal(1500, firstSc.OffsetMs);
        Assert.True(first.NextCursor > 0);
        var next = await ReadAsync(query with { Cursor = first.NextCursor });
        var secondSc = Assert.Single(next.Items);
        Assert.Equal(firstSc.Text, secondSc.Text);
        Assert.NotEqual(firstSc.Id, secondSc.Id);
        Assert.Equal(50m, secondSc.Amount);
        Assert.Equal(first.Revision, next.Revision);
        Assert.Null(next.NextCursor);
        var samples = await archiveReader.SampleAsync(input, [source], "report-owner", "42", timeout.Token);
        Assert.Equal(firstSc, Assert.Single(samples, item => item.Kind == "SuperChat"));

        var danmu = Assert.Single((await ReadAsync(query with { Kind = "Danmu", Search = "原始正文" })).Items);
        Assert.Equal("   原始正文  ❤ ", danmu.Text);
        Assert.Null(danmu.Amount);
        Assert.Equal("T: 原始同传", Assert.Single((await ReadAsync(query with { Kind = "Translation" })).Items).Text);
        var personalTranslation = await archiveReader.ReadAsync(input, source, query with { Kind = "Translation" },
            "report-owner", "42", "zh-CN", timeout.Token, restrictSubject: true);
        Assert.Equal("T: 本人同传", Assert.Single(personalTranslation.Items).Text);
        Assert.Null(personalTranslation.NextCursor);
        Assert.True(await archiveReader.IsRevisionCurrentAsync(input, source, "report-owner", "Translation", personalTranslation.Revision,
            timeout.Token));
        Assert.Equal(nameof(MessageCode.REQUEST_INVALID), (await ReadAsync(query with { FromMs = 999 })).Error);
        Assert.Equal(nameof(MessageCode.REQUEST_INVALID), (await ReadAsync(query with { SourceId = "another-source" })).Error);

        var path = Path.Combine(fixture.Workspace.Paths.RecordsDirectory, session.DirectoryPath, "弹幕", "事件.jsonl");
        await File.AppendAllTextAsync(path, "\n", timeout.Token);
        Assert.Equal(nameof(MessageCode.AI_SOURCE_UNAVAILABLE), (await ReadAsync(query)).Error);
        Assert.False(await archiveReader.IsRevisionCurrentAsync(input, source, "report-owner", "Translation", personalTranslation.Revision,
            timeout.Token));

        Task<AiAudienceArchivePage> ReadAsync(AiAudienceArchiveQuery request) =>
            archiveReader.ReadAsync(input, source, request, "report-owner", "42", "zh-CN", timeout.Token);
    }

    [Fact]
    public async Task MarkerPagesUseSharedCalibratedEntriesAndInvalidateTheRevisionAfterAlignment()
    {
        await using var fixture = await AiMongoFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var reader = new EventArchiveReader();
        var (archiveReader, archives, markers) = Create(fixture, reader);
        var session = await SeedSessionAsync(fixture, timeout.Token);
        var uploader = new LiveMarkerActor("uploader", "上传者", false);
        var yaml = FormattableString.Invariant($"""
            StartTime: "{session.StartedAtUtc:O}"
            Marker:
              - RealDateTime: "{session.StartedAtUtc.AddMilliseconds(900):O}"
                LiveTime: "00:00:00.900"
                Message: "场次事件"
                MarkerColor: Blue
              - RealDateTime: "{session.StartedAtUtc.AddMilliseconds(1900):O}"
                LiveTime: "00:00:01.900"
                Message: "另一条记录"
                MarkerColor: Orange
            """);
        await using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
        var file = await markers.UploadAsync(session.Id, bytes, "记录.yaml", "UTC", 300, uploader, timeout.Token);
        var input = await ReportAsync(archives, session, timeout.Token);
        var source = Assert.Single(await archiveReader.DescribeAsync(input, Aliases(), timeout.Token));
        var query = new AiAudienceArchiveQuery { SourceId = source.Id, Kind = "LiveMarker", FromMs = 1000, ToMs = 2500, Limit = 1 };

        var personalMarker = await archiveReader.ReadAsync(input, source, query, "report-owner", "42", "zh-CN", timeout.Token,
            restrictSubject: true);
        Assert.Equal(nameof(MessageCode.REQUEST_INVALID), personalMarker.Error);
        Assert.Empty(personalMarker.Items);
        var first = await ReadAsync(query);
        Assert.Null(first.Error);
        var marker = Assert.Single(first.Items);
        Assert.Equal("场次事件", marker.Text);
        Assert.Equal(1200, marker.OffsetMs);
        Assert.True(first.NextCursor > 0);
        var next = await ReadAsync(query with { Cursor = first.NextCursor });
        Assert.Equal(2200, Assert.Single(next.Items).OffsetMs);
        Assert.Equal(first.Revision, next.Revision);
        Assert.Null(next.NextCursor);
        Assert.True(await archiveReader.IsRevisionCurrentAsync(input, source, "report-owner", query.Kind, first.Revision, timeout.Token));
        var samples = await archiveReader.SampleAsync(input, [source], "report-owner", "42", timeout.Token);
        Assert.Equal(marker, Assert.Single(samples, item => item.Kind == "LiveMarker"));

        await markers.AlignAsync(session.Id, file.Id, 500, uploader, timeout.Token);
        var aligned = await ReadAsync(query);
        Assert.NotEqual(first.Revision, aligned.Revision);
        Assert.Equal(1400, Assert.Single(aligned.Items).OffsetMs);
        Assert.False(await archiveReader.IsRevisionCurrentAsync(input, source, "report-owner", query.Kind, first.Revision, timeout.Token));
        Assert.True(await archiveReader.IsRevisionCurrentAsync(input, source, "report-owner", query.Kind, aligned.Revision, timeout.Token));

        Task<AiAudienceArchivePage> ReadAsync(AiAudienceArchiveQuery request) =>
            archiveReader.ReadAsync(input, source, request, "report-owner", "42", "zh-CN", timeout.Token);
    }

    private static (OperationsAudienceArchiveReader Reader, OperationsAnalyticsArchiveCatalog Archives, SessionLiveMarkerService Markers)
        Create(AiMongoFixture fixture, EventArchiveReader reader)
    {
        fixture.Settings.Value.TimeZone = "UTC";
        var paths = fixture.Workspace.Paths;
        var archives = new OperationsAnalyticsArchiveCatalog(fixture.Mongo, paths, fixture.Settings, TimeProvider.System);
        var markers = new SessionLiveMarkerService(fixture.Library, fixture.Settings, paths, fixture.MarkerFiles, new(), fixture.Mongo);
        return (new(reader, archives, markers, fixture.Settings), archives, markers);
    }

    private static async Task<BroadcastSession> SeedSessionAsync(AiMongoFixture fixture, CancellationToken cancellationToken)
    {
        var session = await fixture.SeedAsync();
        var start = new DateTime(2026, 1, 15, 23, 59, 59, DateTimeKind.Utc);
        session.RoomId = 77;
        session.StartedAtUtc = start;
        session.EndedAtUtc = start.AddMinutes(2);
        await fixture.Mongo.Collection<BroadcastSession>("sessions").ReplaceOneAsync(item => item.Id == session.Id, session,
            cancellationToken: cancellationToken);
        return session;
    }

    private static async Task<OperationsAnalyticsReportInput> ReportAsync(OperationsAnalyticsArchiveCatalog archives, BroadcastSession session,
        CancellationToken cancellationToken)
    {
        var archive = await archives.FindAsync(session.Id, cancellationToken);
        Assert.NotNull(archive);
        var date = DateOnly.FromDateTime(session.StartedAtUtc.AddSeconds(1));
        return new()
        {
            TimeZone = "UTC", Query = new() { RoomIds = [session.RoomId.ToString(CultureInfo.InvariantCulture)], StartDate = date, EndDate = date },
            Sources = [new() { Id = "0", SessionId = session.Id, Fingerprint = archive.Input.Fingerprint }]
        };
    }

    private static IReadOnlyDictionary<string, string> Aliases() => new Dictionary<string, string> { ["77"] = "直播间 1" };

    private static RecordedEventEnvelope Event(string kind, double offset, string uid, string text, decimal? amount = null) =>
        new() { Kind = kind, OffsetMs = offset, UserId = uid, Text = text, Amount = amount };
}
