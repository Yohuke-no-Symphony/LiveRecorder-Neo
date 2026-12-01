using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class OperationsAnalyticsMultiRoomSharesHttpTests
{
    [MongoHttpFact]
    public async Task UsesOnlyTheOwnersPublishedRoomArtifactWithValidatedFilters()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var profile = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var ownerId = profile["user"]!["id"]!.GetValue<string>();
        var query = new OperationsAnalyticsQuery { RoomIds = ["123", "456"], StartDate = new(2026, 11, 29), EndDate = new(2026, 11, 30) };
        var historical = await SnapshotAsync(fixture, ownerId, query);
        var foreign = await SnapshotAsync(fixture, "other-account", query);
        var personal = await SnapshotAsync(fixture, ownerId, query with { Uid = "42" });
        var jobs = fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        await jobs.InsertManyAsync([historical, foreign, personal]);

        using var valid = await AskAsync(historical, new() { RequiredRoomIds = ["456", "123", "123"], MinRevenue = 25, MinInteractions = 2 });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var response = (await valid.Content.ReadFromJsonAsync<OperationsAnalyticsMultiRoomShares>())!;
        Assert.Equal(1L, response.MatchingUsers);
        Assert.Equal(25m, response.ObservedAmount);
        Assert.Equal(new OperationsAnalyticsMultiRoomShare[] { new("123", 1, 1m, 0m, 0m), new("456", 1, 1m, 25m, 1m) }, response.Rooms);
        using var denied = await AskAsync(foreign, new());
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var wrongReportType = await AskAsync(personal, new());
        Assert.Equal(HttpStatusCode.BadRequest, wrongReportType.StatusCode);
        using var outOfScope = await AskAsync(historical, new() { RequiredRoomIds = ["999"] });
        Assert.Equal(HttpStatusCode.BadRequest, outOfScope.StatusCode);
        using var inverted = await AskAsync(historical, new() { MinRooms = 4, MaxRooms = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);
        using var noSnapshot = await AskAsync(historical, new(), allowSnapshot: false);
        Assert.Equal(HttpStatusCode.Conflict, noSnapshot.StatusCode);

        Task<HttpResponseMessage> AskAsync(OperationsAnalyticsJob job, OperationsAnalyticsMultiRoomSharesQuery filters, bool allowSnapshot = true) =>
            fixture.Admin.SendAsync(HttpMethod.Post, $"/api/operations-analytics/reports/{job.Id}/multi-room-shares?snapshot={allowSnapshot}", filters);
    }

    private static async Task<OperationsAnalyticsJob> SnapshotAsync(HttpServerFixture fixture, string ownerId, OperationsAnalyticsQuery query)
    {
        var job = new OperationsAnalyticsJob
        {
            OwnerId = ownerId, Kind = OperationsAnalyticsAssignment.BUILD_REPORT, State = "Completed",
            Fingerprint = "report-version", ReportScopeFingerprint = "historical-source-version", ReportTimeZone = "UTC", ReportQuery = query
        };
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(job.Id)));
        var directory = Path.Combine(fixture.DataDirectory, "operations-analytics", "reports", key);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "0.index");
        var user = new OperationsAnalyticsUserArtifact
        {
            Detail = new()
            {
                Uid = "42", Metrics = new() { InteractionUsers = 1, PayingUsers = 1, DanmuCount = 2, ObservedAmount = 25 },
                Rooms =
                [
                    new() { RoomId = "123", Metrics = new() { DanmuCount = 1 } },
                    new() { RoomId = "456", Metrics = new() { DanmuCount = 1, ObservedAmount = 25 } }
                ]
            }
        };
        await using (var file = File.Create(path))
        {
            using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
            await WriteEntryAsync(archive, "summary.json", new OperationsAnalyticsReport
            {
                ReportId = job.Id, Fingerprint = job.Fingerprint, TimeZone = "UTC", Query = query, Totals = user.Detail.Metrics
            });
            await WriteEntryAsync(archive, "users/2a.json", new[] { user });
        }
        var bytes = await File.ReadAllBytesAsync(path);
        job.IndexLength = bytes.LongLength;
        job.IndexSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return job;
    }

    private static async Task WriteEntryAsync<T>(ZipArchive archive, string path, T data)
    {
        await using var entry = archive.CreateEntry(path).Open();
        await JsonSerializer.SerializeAsync(entry, data, WorkerProtocol.JsonOptions);
    }
}
