using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Hosting;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>Verifies archived-session discovery, remote processing, and revision-scoped execution.</summary>
public sealed class OperationsAnalyticsWorkerHttpTests
{
    /// <summary>A standalone node indexes historical and newly completed sessions through TCP and HTTP.</summary>
    [MongoHttpFact]
    public async Task StandaloneWorkerBackfillsAndIndexesNewlyClosedSessions()
    {
        using var ports = new TranscodingTestCertificate();
        await using var fixture = await HttpServerFixture.CreateAsync("Production", "--TranscodingControl:Enabled", "true",
            "--TranscodingControl:ListenAddress", "127.0.0.1", "--TranscodingControl:Port", ports.ControlPort.ToString(CultureInfo.InvariantCulture));
        await fixture.InstallAsync();
        var historical = await SeedAsync(fixture, closed: true);
        var active = await SeedAsync(fixture, closed: false, roomId: 456, userName: "");
        var (worker, secret) = await CreateWorkerAsync(fixture);
        var settingsPath = Path.Combine(fixture.DirectoryPath, "analytics-worker.json");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        using (var settings = new WorkerSettingsStore(settingsPath, "Analytics"))
        {
            await settings.SaveAsync(new()
            {
                Worker = new()
                {
                    ApiBaseUrl = fixture.Address.AbsoluteUri, ControlHost = "127.0.0.1", ControlPort = ports.ControlPort,
                    ControlUseTls = false, WorkerId = worker.Id, Secret = secret
                },
                Configuration = worker.Configuration
            }, timeout.Token);
        }

        var logs = new ConcurrentQueue<string>();
        using var analyticsLifetime = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var runtime = AnalyticsApplication.RunAsync(settingsPath, analyticsLifetime.Token, logs.Enqueue);
        try
        {
            var first = await WaitForCompletionAsync(fixture, historical.Id, worker.Id, runtime, logs, timeout.Token);
            Assert.Equal(1, first.Attempt);
            Assert.False(await Jobs(fixture).Find(value => value.Id == active.Id).AnyAsync(timeout.Token));

            await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(value => value.Id == active.Id,
                Builders<BroadcastSession>.Update.Set(value => value.EndedAtUtc, active.StartedAtUtc.AddSeconds(5))
                    .Set(value => value.State, "Completed"), cancellationToken: timeout.Token);
            var second = await WaitForCompletionAsync(fixture, active.Id, worker.Id, runtime, logs, timeout.Token);
            Assert.Equal(1, second.Attempt);

            var directory = Path.Combine(fixture.DataDirectory, "operations-analytics", "indexes");
            var files = Directory.GetFiles(directory, "*.index", SearchOption.AllDirectories);
            Assert.Equal(2, files.Length);
            foreach (var file in files)
            {
                await using var stream = File.OpenRead(file);
                var index = await JsonSerializer.DeserializeAsync<OperationsAnalyticsIndex>(stream, WorkerProtocol.JsonOptions, timeout.Token);
                Assert.NotNull(index);
                Assert.Equal(1, index.SourceCount);
                Assert.Equal(0, index.MissingSourceCount);
                var user = Assert.Single(index.Rows);
                Assert.Equal("42", user.UserId);
                Assert.Equal(1, user.DanmuCount);
                Assert.Equal(1, Assert.Single(user.DanmuFacts!).Sequence);
            }

            await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
            var day = DateOnly.FromDateTime(historical.StartedAtUtc);
            using var submitted = await fixture.Admin.SendAsync(HttpMethod.Post, "/api/operations-analytics/reports",
                new OperationsAnalyticsQuery { RoomIds = ["456", "123", "456"], StartDate = day, EndDate = day });
            Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
            var id = (await submitted.Content.ReadFromJsonAsync<OperationsAnalyticsReportStatus>(timeout.Token))!.Id;
            var reportPath = "/api/operations-analytics/reports/" + id;
            var completedReport = await WaitForReportAsync(fixture.Admin, reportPath, logs, timeout.Token);
            var report = completedReport.Report!;
            Assert.Equal(new[] { "Preparing", "Downloading", "Aggregating", "Uploading", "Reporting" }, completedReport.Stages!.Select(stage => stage.Id));
            Assert.All(completedReport.Stages!, stage =>
            {
                Assert.Equal("Completed", stage.State);
                Assert.Equal(100, stage.Progress);
                Assert.NotNull(stage.StartedAtUtc);
                Assert.NotNull(stage.FinishedAtUtc);
            });
            Assert.Equal(1, report.Totals.InteractionUsers);
            Assert.Equal(2, report.Totals.DanmuCount);
            Assert.Equal(1, Assert.Single(report.Overlaps).Users);
            Assert.Equal(0, report.ExclusiveUsers);
            Assert.Equal(2, Assert.Single(report.RoomDistribution).Count);
            Assert.Equal(2, report.Coverage.IndexedSessions);
            Assert.Equal(2, report.Coverage.SourceCount);
            Assert.Equal(1, Assert.Single(Assert.IsType<OperationsAnalyticsActivityInsights>(report.ActivityInsights).CrossRoomOverlaps).Users);
            var published = await Jobs(fixture).Find(value => value.Id == id).SingleAsync(timeout.Token);
            Assert.Equal(report.Coverage, published.ReportCoverage);
            Assert.Null(published.ReportUserName);
            var combinations = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsCombinationPage>(reportPath + "/combinations", timeout.Token))!;
            Assert.Equal(new[] { "123", "456" }, Assert.Single(combinations.Items).RoomIds);
            Assert.Empty((await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsCombinationPage>(reportPath + "/combinations?page=2", timeout.Token))!.Items);
            using var lookup = await fixture.Admin.SendAsync(HttpMethod.Post, reportPath + "/users/lookup", new { uid = "42" });
            Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
            var userDetail = (await lookup.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>(timeout.Token))!;
            Assert.Equal(2, userDetail.Rooms.Length);
            Assert.Equal("PrivateViewer", userDetail.UserName);
            Assert.True(userDetail.Activity?.HasShortRoomOverlap);
            var rankingPath = reportPath + "/users?rankBy=Interactions&maxRank=1&minInteractions=2&roomId=456";
            var ranking = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsRankingPage>(rankingPath, timeout.Token))!;
            var rankedUser = Assert.Single(ranking.Items);
            Assert.Equal("42", rankedUser.Uid);
            Assert.Equal("PrivateViewer", rankedUser.UserName);
            Assert.Equal(1, rankedUser.Rank);
            Assert.Equal(2, rankedUser.RoomCount);
            Assert.Equal(2m, Assert.Single(ranking.Percentiles, value => value.Metric == "Interactions").P95);
            var valueInsights = Assert.IsType<OperationsAnalyticsValueInsights>(ranking.ValueInsights);
            Assert.Equal(new OperationsAnalyticsPayingRoomFlow(2, 0, 1), Assert.Single(valueInsights.InteractionToPayingRooms));
            Assert.Equal(7, valueInsights.PaymentMethods.Length);
            Assert.All(valueInsights.PaymentMethods, method => Assert.Equal(0, method.Users));

            using var personalRequest = await fixture.Admin.SendAsync(HttpMethod.Post, "/api/operations-analytics/reports",
                report.Query with { Uid = "00042" });
            Assert.Equal(HttpStatusCode.Accepted, personalRequest.StatusCode);
            var personalStatus = (await personalRequest.Content.ReadFromJsonAsync<OperationsAnalyticsReportStatus>(timeout.Token))!;
            Assert.Equal("42", personalStatus.Query?.Uid);
            var personalPath = "/api/operations-analytics/reports/" + personalStatus.Id;
            var personalReport = (await WaitForReportAsync(fixture.Admin, personalPath, logs, timeout.Token)).Report!;
            Assert.Equal(report.Coverage, personalReport.Coverage);
            Assert.Equal("42", personalReport.Query.Uid);
            Assert.Equal(2, personalReport.Totals.DanmuCount);
            Assert.Empty(personalReport.Overlaps);
            var personalJob = await Jobs(fixture).Find(value => value.Id == personalStatus.Id).SingleAsync(timeout.Token);
            Assert.Equal("PrivateViewer", personalJob.ReportUserName);
            using var selected = await fixture.Admin.SendAsync(HttpMethod.Post, personalPath + "/users/lookup", new { uid = "42" });
            Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
            Assert.Equal("PrivateViewer", (await selected.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>(timeout.Token))?.UserName);
            using var unselected = await fixture.Admin.SendAsync(HttpMethod.Post, personalPath + "/users/lookup", new { uid = "43" });
            Assert.Equal(HttpStatusCode.BadRequest, unselected.StatusCode);
            using var personalRanking = await fixture.Admin.Client.GetAsync(personalPath + "/users", timeout.Token);
            Assert.Equal(HttpStatusCode.BadRequest, personalRanking.StatusCode);

            using var unnamedRequest = await fixture.Admin.SendAsync(HttpMethod.Post, "/api/operations-analytics/reports",
                personalReport.Query with { RoomIds = ["456"] });
            unnamedRequest.EnsureSuccessStatusCode();
            var unnamed = (await unnamedRequest.Content.ReadFromJsonAsync<OperationsAnalyticsReportStatus>(timeout.Token))!;
            var unnamedPath = "/api/operations-analytics/reports/" + unnamed.Id;
            await WaitForReportAsync(fixture.Admin, unnamedPath, logs, timeout.Token);
            using var unnamedLookup = await fixture.Admin.SendAsync(HttpMethod.Post, unnamedPath + "/users/lookup?snapshot=true", new { uid = "42" });
            unnamedLookup.EnsureSuccessStatusCode();
            var unnamedDetail = (await unnamedLookup.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>(timeout.Token))!;
            Assert.Equal("42", unnamedDetail.Uid);
            Assert.Null(unnamedDetail.UserName);
            var userHistory = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(
                "/api/operations-analytics/reports?type=user", timeout.Token))!;
            Assert.Equal("PrivateViewer", Assert.Single(userHistory.Items, item => item.Id == personalStatus.Id).UserName);
            Assert.Null(Assert.Single(userHistory.Items, item => item.Id == unnamed.Id).UserName);

            await analyticsLifetime.CancelAsync();
            try
            {
                await runtime.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (OperationCanceledException) when (analyticsLifetime.IsCancellationRequested)
            {
            }
            foreach (var retired in new[] { reportPath, personalPath })
            {
                using var unavailable = await fixture.Admin.SendAsync(HttpMethod.Post, retired + "/ai", new { force = true });
                Assert.Contains(unavailable.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
            }
            using var retiredQuestionApi = await fixture.Admin.SendAsync(HttpMethod.Post, reportPath + "/ai/turns", new { question = "以前的入口" });
            Assert.Contains(retiredQuestionApi.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });

            var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
            var owner = published.OwnerId!;
            var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var group = new JsonObject { ["roomIds"] = new JsonArray("456", "123"), ["startDate"] = date, ["endDate"] = date };
            var viewer = group.DeepClone().AsObject();
            viewer["uid"] = "00042";
            Task<JsonNode> Discover(JsonObject query) => tools.ReadAsync(owner, "list_reports", query, DateTime.UtcNow, timeout.Token);
            var groupResult = Assert.Single((await Discover(group))["items"]!.AsArray())!;
            Assert.Equal(id, groupResult["reportId"]!.ToString());
            Assert.Equal("/operations-analytics?report=" + id, groupResult["url"]!.ToString());
            Assert.Equal(personalStatus.Id, Assert.Single((await Discover(viewer))["items"]!.AsArray())!["reportId"]!.ToString());
            foreach (var mismatch in new JsonObject[]
            {
                new() { ["roomIds"] = new JsonArray("123") }, new() { ["roomIds"] = new JsonArray("123", "456", "789") },
                new() { ["endDate"] = day.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                new() { ["uid"] = "100" }
            })
            {
                var requested = group.DeepClone().AsObject();
                foreach (var field in mismatch)
                {
                    requested[field.Key] = field.Value?.DeepClone();
                }
                Assert.Empty((await Discover(requested))["items"]!.AsArray());
            }
            Assert.Empty((await tools.ReadAsync(owner, "list_reports", group, published.CreatedAtUtc.AddSeconds(-1), timeout.Token))["items"]!.AsArray());
            var reused = await tools.ExecuteApprovedAsync(owner, "new-approval", "create_report", group, timeout.Token);
            Assert.True(reused["reused"]!.GetValue<bool>());
            Assert.Equal(groupResult["url"]!.ToString(), reused["url"]!.ToString());
            Assert.Equal(3, await Jobs(fixture).CountDocumentsAsync(j => j.Kind == OperationsAnalyticsAssignment.BUILD_REPORT, cancellationToken: timeout.Token));
            var forced = group.DeepClone().AsObject();
            forced["regenerate"] = true;
            var fresh = await tools.ExecuteApprovedAsync(owner, "fresh-approval", "create_report", forced, timeout.Token);
            Assert.False(fresh["reused"]!.GetValue<bool>());
            Assert.NotEqual(id, fresh["reportId"]!.ToString());
            var freshRetry = await tools.ExecuteApprovedAsync(owner, "fresh-approval", "create_report", forced, timeout.Token);
            Assert.Equal(fresh["url"]!.ToString(), freshRetry["url"]!.ToString());
            Assert.Equal(4, await Jobs(fixture).CountDocumentsAsync(j => j.Kind == OperationsAnalyticsAssignment.BUILD_REPORT, cancellationToken: timeout.Token));

            await File.AppendAllTextAsync(ArchivePath(fixture, historical), "\n", timeout.Token);
            Assert.Empty((await Discover(group))["items"]!.AsArray());
            Assert.Empty((await Discover(viewer))["items"]!.AsArray());
            var historicalDetail = await tools.ReadAsync(owner, "read_report", new() { ["reportId"] = id }, DateTime.UtcNow, timeout.Token);
            Assert.Equal(groupResult["url"]!.ToString(), historicalDetail["url"]!.ToString());
            Assert.Equal("Stale", historicalDetail["status"]!.ToString());
            var stale = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsReportStatus>(reportPath, timeout.Token))!;
            Assert.Equal("Stale", stale.Status);
            Assert.Null(stale.Report);
            using var staleLookup = await fixture.Admin.SendAsync(HttpMethod.Post, reportPath + "/users/lookup", new { uid = "42" });
            Assert.Equal(HttpStatusCode.Conflict, staleLookup.StatusCode);
            using var staleRanking = await fixture.Admin.Client.GetAsync(rankingPath, timeout.Token);
            Assert.Equal(HttpStatusCode.Conflict, staleRanking.StatusCode);
            var historicalRanking = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsRankingPage>(
                rankingPath + "&snapshot=true", timeout.Token))!;
            Assert.Equal("42", Assert.Single(historicalRanking.Items).Uid);
            var historicalInsights = Assert.IsType<OperationsAnalyticsValueInsights>(historicalRanking.ValueInsights);
            Assert.Equal(valueInsights.InteractionToPayingRooms, historicalInsights.InteractionToPayingRooms);
            Assert.All(historicalInsights.PaymentMethods, method => Assert.Equal(0, method.Users));

            File.Delete(fixture.App.Services.GetRequiredService<OperationsAnalyticsIndexStore>().ReportInputPath(personalJob));
            using var historicalUser = await fixture.Admin.SendAsync(HttpMethod.Post, personalPath + "/users/lookup?snapshot=true", new { uid = "42" });
            historicalUser.EnsureSuccessStatusCode();
            Assert.Equal("PrivateViewer", (await historicalUser.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>(timeout.Token))?.UserName);
        }
        finally
        {
            await timeout.CancelAsync();
            try
            {
                await runtime.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
            }
        }
    }

    /// <summary>The dedicated permission is off by default and report access remains bound to the initiating account.</summary>
    [MongoHttpFact]
    public async Task ReportPermissionIsIndependentAndOwnerScoped()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var archived = await SeedAsync(fixture, closed: true);
        var member = await fixture.CreateUserAsync("operations-owner@example.test");
        var browser = fixture.NewBrowser();
        await browser.LoginAsync(member.Email, HttpServerFixture.USER_PASSWORD);
        Assert.DoesNotContain(PermissionIds.VIEW_OPERATIONS_ANALYTICS, member.Permissions);
        var permissionEndpoint = "/api/admin/users/" + member.Id + "/permissions";
        using var oldGrant = await fixture.Admin.SendAsync(HttpMethod.Put, permissionEndpoint,
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_ANALYTICS });
        Assert.Equal(HttpStatusCode.OK, oldGrant.StatusCode);
        using var denied = await browser.Client.GetAsync("/api/operations-analytics/rooms");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, permissionEndpoint,
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        var catalog = (await browser.Client.GetFromJsonAsync<OperationsAnalyticsRoomsResponse>("/api/operations-analytics/rooms"))!;
        Assert.Equal(14, catalog.Defaults.RecentDays);
        Assert.Equal(catalog.Defaults.RecentDays - 1, catalog.DefaultEndDate.DayNumber - catalog.DefaultStartDate.DayNumber);
        Assert.Equal("123", Assert.Single(catalog.Rooms).Id);
        Assert.Equal("123", Assert.Single(catalog.ArchivedRoomIds));
        var day = DateOnly.FromDateTime(archived.StartedAtUtc);
        using var requested = await browser.SendAsync(HttpMethod.Post, "/api/operations-analytics/reports",
            new OperationsAnalyticsQuery { RoomIds = ["123"], StartDate = day, EndDate = day });
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var id = (await requested.Content.ReadFromJsonAsync<OperationsAnalyticsReportStatus>())!.Id;
        var path = "/api/operations-analytics/reports/" + id;
        using var owner = await browser.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        using var outsider = await fixture.Admin.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
        using var outsiderRanking = await fixture.Admin.Client.GetAsync(path + "/users?snapshot=true");
        Assert.Equal(HttpStatusCode.NotFound, outsiderRanking.StatusCode);
        using var revoked = await fixture.Admin.SendAsync(HttpMethod.Put, permissionEndpoint, new[] { PermissionIds.VIEW_RECORDINGS });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        using var after = await browser.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        using var afterRanking = await browser.Client.GetAsync(path + "/users?snapshot=true");
        Assert.Equal(HttpStatusCode.Forbidden, afterRanking.StatusCode);
    }

    /// <summary>Expired leases and superseded archives lose source and publication access.</summary>
    [MongoHttpFact]
    public async Task ReassignsExpiredLeaseAndRejectsSupersededPublication()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var session = await SeedAsync(fixture, closed: true);
        var missing = await SeedAsync(fixture, closed: true, archive: false);
        var scheduler = fixture.App.Services.GetRequiredService<OperationsAnalyticsScheduler>();
        await scheduler.ReconcileSessionAsync(session.Id);
        await scheduler.ReconcileSessionAsync(missing.Id);
        Assert.Equal("Unavailable", (await Jobs(fixture).Find(value => value.Id == missing.Id).SingleAsync()).State);
        var (oldWorker, oldSecret) = await CreateWorkerAsync(fixture);
        var (newWorker, newSecret) = await CreateWorkerAsync(fixture);
        var coordinator = fixture.App.Services.GetRequiredService<TranscodingCoordinator>();
        var incompatible = await coordinator.HeartbeatAsync(oldWorker.Id, new()
        {
            AppliedConfigurationRevision = oldWorker.ConfigurationRevision,
            Capabilities = new() { AnalyticsExecutionVersion = OperationsAnalyticsAssignment.EXECUTION_VERSION - 1 }
        });
        Assert.Empty(incompatible.AnalyticsAssignments);
        var first = await ClaimAsync(coordinator, oldWorker);
        Assert.Equal(session.Id, first.JobId);
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var assigned = await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>($"/api/admin/worker-tasks/analytics/{session.Id}");
        Assert.NotNull(assigned);
        Assert.Equal(new[] { "Preparing", "Downloading", "Indexing", "Uploading", "Reporting" }, assigned.Stages.Select(stage => stage.Id));
        Assert.All(assigned.Stages, stage => Assert.Equal("Pending", stage.State));

        using (var sourceRequest = Request(HttpMethod.Get, "sources/0", first, oldWorker, oldSecret))
        {
            sourceRequest.Headers.Range = new RangeHeaderValue(0, 1);
            using var response = await fixture.Admin.Client.SendAsync(sourceRequest);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal(2, (await response.Content.ReadAsByteArrayAsync()).Length);
        }
        await Jobs(fixture).UpdateOneAsync(value => value.Id == session.Id,
            Builders<OperationsAnalyticsJob>.Update.Set(value => value.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(-1)));
        var second = await ClaimAsync(coordinator, newWorker);
        Assert.Equal(first.Attempt + 1, second.Attempt);
        using (var request = Request(HttpMethod.Get, "input", first, oldWorker, oldSecret))
        using (var response = await fixture.Admin.Client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        await File.AppendAllTextAsync(ArchivePath(fixture, session), "\n");
        using (var request = Request(HttpMethod.Get, "input", second, newWorker, newSecret))
        using (var response = await fixture.Admin.Client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        await scheduler.ReconcileSessionAsync(session.Id);
        var third = await ClaimAsync(coordinator, newWorker);
        Assert.Equal(second.Attempt + 1, third.Attempt);
        Assert.NotEqual(second.Fingerprint, third.Fingerprint);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new OperationsAnalyticsIndex
        {
            Fingerprint = third.Fingerprint, SessionId = session.Id, RoomId = session.RoomId, SourceCount = 1
        }, WorkerProtocol.JsonOptions);
        var midpoint = bytes.Length / 2;
        await AppendAsync(fixture, third, newWorker, newSecret, bytes, 0, midpoint);
        using (var request = Request(HttpMethod.Head, "index", third, newWorker, newSecret))
        {
            request.Headers.Add("Upload-Length", bytes.Length.ToString(CultureInfo.InvariantCulture));
            using var response = await fixture.Admin.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(midpoint.ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("Upload-Offset")));
        }
        await AppendAsync(fixture, third, newWorker, newSecret, bytes, midpoint, bytes.Length - midpoint);
        var upload = new OperationsAnalyticsIndexUpload
        {
            Fingerprint = third.Fingerprint, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes))
        };
        for (var index = 0; index < 2; index++)
        {
            using var request = Request(HttpMethod.Post, "complete", third, newWorker, newSecret);
            request.Content = JsonContent.Create(upload);
            using var response = await fixture.Admin.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        using (var request = Request(HttpMethod.Post, "complete", second, newWorker, newSecret))
        {
            request.Content = JsonContent.Create(upload with { Fingerprint = second.Fingerprint });
            using var response = await fixture.Admin.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        var published = await Jobs(fixture).Find(value => value.Id == session.Id).SingleAsync();
        Assert.Equal("Completed", published.State);
        Assert.Equal(upload.Sha256, published.IndexSha256);

        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(value => value.Id == session.Id,
            Builders<BroadcastSession>.Update.Set(value => value.IsTrashed, true));
        await scheduler.ReconcileSessionAsync(session.Id);
        var retired = await Jobs(fixture).Find(value => value.Id == session.Id).SingleAsync();
        Assert.Equal("Retired", retired.State);
        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.DataDirectory, "operations-analytics", "indexes"), "*.index", SearchOption.AllDirectories));
    }

    private static async Task<(TranscodeWorker Worker, string Secret)> CreateWorkerAsync(HttpServerFixture fixture)
    {
        var service = fixture.App.Services.GetRequiredService<TranscodeWorkerService>();
        var (worker, secret) = await service.CreateAsync("Independent analytics node", "Analytics", CancellationToken.None);
        var configuration = worker.Configuration with
        {
            TempDirectory = Path.Combine(fixture.DirectoryPath, worker.Id),
            MinimumFreeBytes = 0
        };
        return (await service.UpdateAsync(worker.Id, worker.Name, true, configuration, worker.ConfigurationRevision, CancellationToken.None), secret);
    }

    private static async Task<BroadcastSession> SeedAsync(HttpServerFixture fixture, bool closed, bool archive = true, long roomId = 123,
        string userName = "PrivateViewer")
    {
        var started = DateTime.UtcNow.Date.AddDays(-30);
        var session = new BroadcastSession
        {
            RoomId = roomId, StreamerId = "analytics-target", Title = "Operations fixture", DirectoryPath = Guid.NewGuid().ToString("N"),
            StartedAtUtc = started, EndedAtUtc = closed ? started.AddSeconds(5) : null,
            CreatedAtUtc = started, HasDanmu = true, State = closed ? "Completed" : "Recording"
        };
        if (archive)
        {
            var path = ArchivePath(fixture, session);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllLinesAsync(path, [JsonSerializer.Serialize(new RecordedEventEnvelope
            {
                Kind = "Danmu", Sequence = 1, EventId = "example-1", OffsetMs = 1000, UserId = "42",
                UserName = userName, Text = "喜欢直播配乐 @PrivateViewer audience-private@example.test UID: 42"
            }, JsonFiles.Options)]);
        }
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(new()
        {
            SessionId = session.Id, Revision = session.MediaRevision, StartOffsetMs = 0, DurationMs = 5000, IsClosed = true
        });
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        return session;
    }

    private static string ArchivePath(HttpServerFixture fixture, BroadcastSession session) =>
        Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕", "事件.jsonl");

    private static IMongoCollection<OperationsAnalyticsJob> Jobs(HttpServerFixture fixture) =>
        fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);

    private static async Task<OperationsAnalyticsJob> WaitForCompletionAsync(HttpServerFixture fixture, string sessionId, string workerId,
        Task runtime, ConcurrentQueue<string> logs, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (runtime.IsCompleted)
            {
                await runtime;
                Assert.Fail("Analytics runtime stopped before completing the task.");
            }
            var job = await Jobs(fixture).Find(value => value.Id == sessionId).FirstOrDefaultAsync(cancellationToken);
            if (job?.State is "Completed" or "Failed")
            {
                Assert.True(job.State == "Completed", job.ErrorCode + "\n" + string.Join('\n', logs));
                Assert.Equal(workerId, job.WorkerId);
                return job;
            }
            await Task.Delay(100, cancellationToken);
        }
    }

    private static async Task<OperationsAnalyticsAssignment> ClaimAsync(TranscodingCoordinator coordinator, TranscodeWorker worker) =>
        Assert.Single((await coordinator.HeartbeatAsync(worker.Id, new()
        {
            AppliedConfigurationRevision = worker.ConfigurationRevision,
            Capabilities = new() { AnalyticsExecutionVersion = OperationsAnalyticsAssignment.EXECUTION_VERSION }
        })).AnalyticsAssignments);

    internal static async Task<OperationsAnalyticsReportStatus> WaitForReportAsync(HttpBrowser browser, string path, ConcurrentQueue<string> logs,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var status = (await browser.Client.GetFromJsonAsync<OperationsAnalyticsReportStatus>(path, cancellationToken))!;
            if (status.Status is "Completed" or "Partial" or "Failed" or "Stale" or "Empty")
            {
                Assert.True(status.Status == "Completed", status.Status + " " + status.ErrorCode + "\n" + string.Join('\n', logs));
                return status;
            }
            await Task.Delay(200, cancellationToken);
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string endpoint, OperationsAnalyticsAssignment assignment,
        TranscodeWorker worker, string secret)
    {
        var request = new HttpRequestMessage(method, $"/api/worker/analytics/jobs/{assignment.JobId}/{endpoint}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        request.Headers.Add("X-Worker-Id", worker.Id);
        request.Headers.Add("X-Analytics-Attempt", assignment.Attempt.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Analytics-Lease-Token", assignment.LeaseToken);
        return request;
    }

    private static async Task AppendAsync(HttpServerFixture fixture, OperationsAnalyticsAssignment assignment, TranscodeWorker worker, string secret,
        byte[] bytes, int offset, int length)
    {
        using var request = Request(HttpMethod.Put, "index", assignment, worker, secret);
        request.Headers.Add("Upload-Length", bytes.Length.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("Upload-Offset", offset.ToString(CultureInfo.InvariantCulture));
        request.Content = new ByteArrayContent(bytes, offset, length);
        using var response = await fixture.Admin.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((offset + length).ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("Upload-Offset")));
    }
}
