using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>覆盖账号隔离、旧快照回顾和待处理作业的删除保护。</summary>
public sealed class OperationsAnalyticsHistoryHttpTests
{
    private const string REPORTS = "/api/operations-analytics/reports";

    /// <summary>对历史成品分页、保留可回顾的版本，并清理关联分析结果。</summary>
    [MongoHttpFact]
    public async Task ListsAndDeletesPrivateSnapshotsWithoutReopeningStaleAiSources()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var user = await fixture.CreateUserAsync("operations-history@example.test");
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/permissions",
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.GENERATE_ANALYTICS });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        var owner = fixture.NewBrowser();
        await owner.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);

        var streamer = new Streamer { RoomId = 123, Name = "月光电台", AvatarUrl = "https://avatars.example.test/123.png" };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var today = new DateOnly(2026, 11, 30);
        var query = new OperationsAnalyticsQuery { RoomIds = ["123"], StartDate = today.AddDays(-6), EndDate = today };
        var snapshot = Job(user.Id, query, "Completed", DateTime.UtcNow);
        var queued = Job(user.Id, query, "Queued", snapshot.CreatedAtUtc.AddMinutes(-1));
        var directory = await WriteSnapshotAsync(fixture, snapshot);
        var jobs = fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var older = Enumerable.Range(2, 25)
            .Select(index => Job(user.Id, query, "Empty", snapshot.CreatedAtUtc.AddMinutes(-index))).ToArray();
        await jobs.InsertManyAsync([snapshot, queued, ..older, Job("other-account", query, "Empty", snapshot.CreatedAtUtc)]);

        var first = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS))!;
        var second = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS + "?page=2"))!;
        Assert.Equal(27, first.Total);
        Assert.Equal(24, first.PageSize);
        Assert.Equal(first.PageSize, first.Items.Count);
        Assert.Equal(3, second.Items.Count);
        Assert.Equal(snapshot.Id, first.Items[0].Id);
        Assert.Equal($"/api/streamers/{streamer.Id}/avatar", Assert.Single(first.Items[0].Rooms).AvatarUrl);
        Assert.True(first.Items[0].CanDelete);
        Assert.False(first.Items[1].CanDelete);
        Assert.Equal(older[^1].Id, second.Items[^1].Id);
        Assert.Empty((await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS))!.Items);

        var path = REPORTS + "/" + snapshot.Id;
        using var denied = await fixture.Admin.SendAsync(HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var busyReport = await owner.SendAsync(HttpMethod.Delete, REPORTS + "/" + queued.Id);
        Assert.Equal(HttpStatusCode.Conflict, busyReport.StatusCode);
        var current = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsReportStatus>(path))!;
        Assert.Equal("Stale", current.Status);
        Assert.Null(current.Report);
        var historical = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsReportStatus>(path + "?snapshot=true"))!;
        Assert.Equal("Stale", historical.Status);
        Assert.Equal(snapshot.Id, historical.Report?.ReportId);
        Assert.Equal(query.StartDate, historical.Query?.StartDate);
        var combinations = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsCombinationPage>(path + "/combinations?snapshot=true"))!;
        Assert.Equal(1, Assert.Single(combinations.Items).Users);
        using var lookup = await owner.SendAsync(HttpMethod.Post, path + "/users/lookup?snapshot=true", new { uid = "42" });
        var previousUser = (await lookup.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>())!;
        Assert.Equal("42", previousUser.Uid);
        Assert.Null(previousUser.UserName);
        var rankingPath = path + "/users?snapshot=true&minRevenue=1000";
        var ranking = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsRankingPage>(rankingPath))!;
        Assert.Empty(ranking.Items);
        var insights = Assert.IsType<OperationsAnalyticsValueInsights>(ranking.ValueInsights);
        Assert.Equal(new OperationsAnalyticsPayingRoomFlow(1, 1, 1), Assert.Single(insights.InteractionToPayingRooms));
        Assert.Equal(7, insights.PaymentMethods.Length);
        Assert.Equal(new[] { "SuperChat", "Gift" }, Assert.Single(insights.PaymentMethods, combination => combination.Users == 1).Methods);
        using var deniedRanking = await fixture.Admin.Client.GetAsync(rankingPath);
        Assert.Equal(HttpStatusCode.NotFound, deniedRanking.StatusCode);
        using var aiStatus = await owner.SendAsync(HttpMethod.Post, path + "/ai/status", new { });
        Assert.Equal(HttpStatusCode.Conflict, aiStatus.StatusCode);
        using var staleGenerate = await owner.SendAsync(HttpMethod.Post, path + "/ai", new { });
        Assert.Equal(HttpStatusCode.Conflict, staleGenerate.StatusCode);

        var aiJobs = fixture.Context.Collection<AiAnalysisJob>("ai_analysis_jobs");
        var aiJob = new AiAnalysisJob { OperationsReportId = snapshot.Id, OwnerId = user.Id, Purpose = AiJobPurposes.AUDIENCE_PREFERENCES };
        await aiJobs.InsertOneAsync(aiJob);
        var active = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS))!;
        Assert.False(active.Items[0].CanDelete);
        using var busyAi = await owner.SendAsync(HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.Conflict, busyAi.StatusCode);
        Assert.Contains(nameof(MessageCode.OPERATIONS_ANALYTICS_REPORT_DELETE_BUSY), await busyAi.Content.ReadAsStringAsync());
        await aiJobs.UpdateOneAsync(value => value.Id == aiJob.Id, Builders<AiAnalysisJob>.Update.Set(value => value.State, "Completed")
            .Set(value => value.Result.AudiencePreferences, new AiAudiencePreferencesResult { Overview = "已保存的偏好结论" }));
        using var historicalAi = await owner.SendAsync(HttpMethod.Post, path + "/ai/status?snapshot=true", new { });
        Assert.Equal("已保存的偏好结论", (await historicalAi.Content.ReadFromJsonAsync<AiAudiencePreferencesStatus>())?.Result?.Overview);
        using var deniedAi = await fixture.Admin.Client.GetAsync(path + "/ai/" + aiJob.Id + "?snapshot=true");
        Assert.Equal(HttpStatusCode.NotFound, deniedAi.StatusCode);
        var contextDirectory = Path.Combine(fixture.DataDirectory, "ai", "contexts", aiJob.Id);
        Directory.CreateDirectory(contextDirectory);
        await File.WriteAllTextAsync(Path.Combine(contextDirectory, "1-1.json"), "{}");

        using var deleted = await owner.SendAsync(HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False(Directory.Exists(directory));
        Assert.False(Directory.Exists(contextDirectory));
        Assert.False(await aiJobs.Find(value => value.Id == aiJob.Id).AnyAsync());
        using var removed = await owner.Client.GetAsync(path + "?snapshot=true");
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        var refreshed = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS))!;
        Assert.Equal(26, refreshed.Total);
        Assert.Equal(queued.Id, refreshed.Items[0].Id);
    }

    private static OperationsAnalyticsJob Job(string ownerId, OperationsAnalyticsQuery query, string state, DateTime created) =>
        new()
        {
            OwnerId = ownerId, Kind = OperationsAnalyticsAssignment.BUILD_REPORT, State = state, CreatedAtUtc = created,
            Fingerprint = "historical-version", ReportScopeFingerprint = "old-source-version", ReportTimeZone = "UTC",
            ReportQuery = query, ReportRooms = [new() { Id = "123", Name = "月光电台", StreamerId = "room:123" }]
        };

    private static async Task<string> WriteSnapshotAsync(HttpServerFixture fixture, OperationsAnalyticsJob job)
    {
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(job.Id)));
        var directory = Path.Combine(fixture.DataDirectory, "operations-analytics", "reports", key);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "0.index");
        await using (var file = File.Create(path))
        {
            using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
            var metrics = new OperationsAnalyticsMetrics
            {
                InteractionUsers = 1, PayingUsers = 1, ObservedAmount = 35, SuperChatAmount = 30, GiftAmount = 5
            };
            await WriteEntryAsync(archive, "summary.json", new OperationsAnalyticsReport
            {
                ReportId = job.Id, Fingerprint = job.Fingerprint, Query = job.ReportQuery!, TimeZone = "UTC", CombinationCount = 1,
                Totals = metrics
            });
            await WriteEntryAsync(archive, "combinations/1.json",
                new[] { new OperationsAnalyticsCombination { RoomIds = ["123"], Users = 1, ObservedAmount = metrics.ObservedAmount } });
            await WriteEntryAsync(archive, "users/2a.json", new[]
            {
                new OperationsAnalyticsUserArtifact
                {
                    Detail = new() { Uid = "42", Metrics = metrics, Rooms = [new() { RoomId = "123", Metrics = metrics }] }
                }
            });
        }
        var bytes = await File.ReadAllBytesAsync(path);
        job.IndexLength = bytes.LongLength;
        job.IndexSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllTextAsync(Path.Combine(directory, "input.json"), "{}");
        return directory;
    }

    private static async Task WriteEntryAsync<T>(ZipArchive archive, string path, T data)
    {
        await using var entry = archive.CreateEntry(path).Open();
        await JsonSerializer.SerializeAsync(entry, data, WorkerProtocol.JsonOptions);
    }
}
