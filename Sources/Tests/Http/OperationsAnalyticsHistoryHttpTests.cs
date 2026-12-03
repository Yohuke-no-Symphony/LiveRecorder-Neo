using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;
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
            new[] { PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.VIEW_OPERATIONS_ANALYTICS });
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
        Assert.Equal(1, historical.Report?.SchemaVersion);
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
        Assert.Equal(HttpStatusCode.NotFound, aiStatus.StatusCode);
        using var staleGenerate = await owner.SendAsync(HttpMethod.Post, path + "/ai", new { });
        Assert.Equal(HttpStatusCode.NotFound, staleGenerate.StatusCode);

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
        Assert.Equal(HttpStatusCode.NotFound, historicalAi.StatusCode);
        var legacyPersonalAi = new AiAnalysisJob
        {
            OperationsReportId = snapshot.Id, OwnerId = user.Id, Purpose = AiJobPurposes.AUDIENCE_PREFERENCES,
            AudienceUid = "42", State = "Completed", Result = new() { AudiencePreferences = new() { Overview = "旧版个人结果" } }
        };
        await aiJobs.InsertOneAsync(legacyPersonalAi);
        using var personalResult = await owner.Client.GetAsync(path + "/ai/" + legacyPersonalAi.Id + "?snapshot=true");
        Assert.Equal(HttpStatusCode.NotFound, personalResult.StatusCode);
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
        Assert.False(await aiJobs.Find(value => value.Id == legacyPersonalAi.Id).AnyAsync());
        using var removed = await owner.Client.GetAsync(path + "?snapshot=true");
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        var refreshed = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS))!;
        Assert.Equal(26, refreshed.Total);
        Assert.Equal(queued.Id, refreshed.Items[0].Id);

        var personal = Enumerable.Range(0, 25)
            .Select(index => Job(user.Id, query with { Uid = "42" }, "Empty", snapshot.CreatedAtUtc.AddMinutes(1 + index))).ToArray();
        await jobs.InsertManyAsync(personal);
        await jobs.UpdateOneAsync(job => job.Id == queued.Id, Builders<OperationsAnalyticsJob>.Update.Unset("ReportQuery.Uid"));
        var roomHistory = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS + "?type=room"))!;
        Assert.Equal(26, roomHistory.Total);
        Assert.Equal(queued.Id, roomHistory.Items[0].Id);
        Assert.All(roomHistory.Items, item => Assert.Null(item.Query.Uid));
        var userHistory = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsHistoryPage>(REPORTS + "?type=user&page=2"))!;
        Assert.Equal(25, userHistory.Total);
        Assert.Equal(personal[0].Id, Assert.Single(userHistory.Items).Id);
        using var invalidType = await owner.Client.GetAsync(REPORTS + "?type=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidType.StatusCode);
    }

    /// <summary>跨午夜的运营日会从报表范围内的后续归档事件补全昵称。</summary>
    [MongoHttpFact]
    public async Task ResolvesArchivedNicknamesInsideTheOperatingDay()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var profile = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var ownerId = profile["user"]!["id"]!.GetValue<string>();
        var settings = await fixture.App.Services.GetRequiredService<ISettingsStore>().GetAsync();
        var date = new DateOnly(2026, 11, 29);
        var query = new OperationsAnalyticsQuery
        {
            RoomIds = ["123"], StartDate = date, EndDate = date,
            Parameters = new() { OperatingDayStartMinute = 360 }
        };
        var (fromUtc, toUtc) = OperationsAnalyticsCalendar.RangeUtc(query, TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone));
        var start = toUtc.AddSeconds(-4);
        var session = new BroadcastSession
        {
            RoomId = 123, StreamerId = "analytics-target", Title = "Nickname archive",
            DirectoryPath = "nickname-archive", CreatedAtUtc = start, StartedAtUtc = start,
            EndedAtUtc = start.AddSeconds(5), State = "Completed", HasDanmu = true
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(new()
        {
            SessionId = session.Id, Revision = session.MediaRevision, StartOffsetMs = 0, DurationMs = 5000, IsClosed = true
        });
        var archivePath = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕", "事件.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        var archivedEvents = new RecordedEventEnvelope[]
        {
            new() { Kind = "SuperChat", Sequence = 1, EventId = "first", OffsetMs = 1000, UserId = "42", Amount = 30, PriceSource = "ProtocolPaid" },
            new() { Kind = "SuperChat", Sequence = 2, EventId = "second", OffsetMs = 2000, UserId = "42", Amount = 5, PriceSource = "ProtocolPaid", UserName = "归档观众" }
        };
        var messages = Enumerable.Range(0, 40).Select(i => new RecordedEventEnvelope
        {
            Kind = "Danmu", Sequence = i + 3, EventId = "window-" + i, OffsetMs = 2500 + i * 20,
            UserId = "42", UserName = "归档观众", Text = "归档消息 " + i
        });
        await File.WriteAllLinesAsync(archivePath, archivedEvents.Concat(messages).Select(item => JsonSerializer.Serialize(item, JsonFiles.Options)));
        await fixture.App.Services.GetRequiredService<OperationsAnalyticsScheduler>().ReconcileSessionAsync(session.Id);
        var jobs = fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var index = await jobs.Find(job => job.Id == session.Id).SingleAsync();

        async Task<string> SaveSnapshotAsync(DateTime rangeEnd, string? uid = null)
        {
            var job = Job(ownerId, query with { Uid = uid }, "Completed", DateTime.UtcNow);
            job.ReportTimeZone = settings.TimeZone;
            var directory = await WriteSnapshotAsync(fixture, job, start.AddSeconds(1), OperationsAnalyticsReport.CURRENT_SCHEMA_VERSION);
            await JsonFiles.WriteAsync(Path.Combine(directory, "input.json"), new OperationsAnalyticsReportInput
            {
                ReportId = job.Id, Fingerprint = job.Fingerprint, TimeZone = settings.TimeZone, Query = job.ReportQuery!,
                FromUtc = fromUtc, ToUtc = rangeEnd,
                Sources = [new() { Id = "0", SessionId = session.Id, Fingerprint = index.Fingerprint, StartedAtUtc = start }]
            });
            await jobs.InsertOneAsync(job);
            return REPORTS + "/" + job.Id;
        }

        var current = await SaveSnapshotAsync(toUtc);
        var partial = await SaveSnapshotAsync(start.AddSeconds(2));
        var changed = await SaveSnapshotAsync(toUtc);
        var targetedId = (await SaveSnapshotAsync(toUtc, "42")).Split('/')[^1];
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var cutoff = DateTime.UtcNow;
        var sourceList = await tools.ReadAsync(ownerId, "read_report", new() { ["reportId"] = targetedId, ["section"] = "sources" }, cutoff, default);
        var source = Assert.Single(sourceList["data"]!["items"]!.AsArray())!;
        Assert.Equal(session.Id, source["sessionId"]!.GetValue<string>());
        var args = new JsonObject { ["reportId"] = targetedId, ["section"] = "events", ["sourceId"] = source["sourceId"]!.ToString(),
            ["kind"] = "Danmu", ["query"] = "归档消息" };
        var firstEvidence = (await tools.ReadAsync(ownerId, "read_report", args, cutoff, default))["data"]!;
        Assert.Equal(32, firstEvidence["items"]!.AsArray().Count);
        args["cursor"] = firstEvidence["nextCursor"]!.GetValue<int>();
        var lastEvidence = (await tools.ReadAsync(ownerId, "read_report", args, cutoff, default))["data"]!;
        Assert.Equal(8, lastEvidence["items"]!.AsArray().Count);
        Assert.Null(lastEvidence["nextCursor"]);
        Assert.Equal(firstEvidence["revision"]!.ToString(), lastEvidence["revision"]!.ToString());
        args["uid"] = "99";
        Assert.Equal(400, (await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(ownerId, "read_report", args, cutoff, default))).StatusCode);
        args.Remove("uid");
        var live = (await fixture.Admin.Client.GetFromJsonAsync<AnalyticsReport>($"/api/sessions/{session.Id}/analytics?toMs=4000"))!;
        var name = Assert.Single(live.TopUsers).UserName;
        Assert.Equal("归档观众", name);

        var ranking = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsRankingPage>(current + "/users?snapshot=true"))!;
        Assert.Equal(name, Assert.Single(ranking.Items).UserName);
        using var lookup = await fixture.Admin.SendAsync(HttpMethod.Post, current + "/users/lookup?snapshot=true", new { uid = "42" });
        lookup.EnsureSuccessStatusCode();
        Assert.Equal(name, (await lookup.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>())?.UserName);

        var bounded = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsRankingPage>(partial + "/users?snapshot=true"))!;
        Assert.Null(Assert.Single(bounded.Items).UserName);

        await File.AppendAllTextAsync(archivePath, "\n");
        var sourceChanged = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(ownerId, "read_report", args, cutoff, default));
        Assert.Equal(409, sourceChanged.StatusCode);
        var stale = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsRankingPage>(changed + "/users?snapshot=true"))!;
        Assert.Null(Assert.Single(stale.Items).UserName);

    }

    [MongoHttpFact]
    public async Task AgentFollowsApprovedReportThroughStatusAndPrivatePublishedPages()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var user = await fixture.CreateUserAsync("agent-report@example.test");
        var outsider = await fixture.CreateUserAsync("agent-other@example.test");
        var accounts = fixture.Context.Collection<UserAccount>("users");
        var rights = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_LIVE_ARCHIVES,
            PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE]);
        await accounts.UpdateManyAsync(u => u.Id == user.Id || u.Id == outsider.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, rights));
        var streamer = new Streamer { RoomId = 123, Name = "月光电台", IsMonitored = true };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = new BroadcastSession { StreamerId = streamer.Id, RoomId = 123, DirectoryPath = "agent-report-source" };
        var sessions = fixture.Context.Collection<BroadcastSession>("sessions");
        await sessions.InsertOneAsync(session);
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var turn = new AgentTurn { OwnerId = user.Id, ConversationId = "testing-report" };
        var create = new JsonObject { ["roomIds"] = new JsonArray("123"), ["startDate"] = "2026-11-29", ["endDate"] = "2026-11-30" };
        var saved = await tools.ExecuteApprovedAsync(user.Id, "one-approval", "create_report", create, default);
        var repeated = await tools.ExecuteApprovedAsync(user.Id, "one-approval", "create_report", create, default);
        var id = saved["reportId"]!.GetValue<string>();
        Assert.Equal(id, repeated["reportId"]!.GetValue<string>());
        var pageUrl = "/operations-analytics?report=" + id;
        Assert.Equal(pageUrl, saved["url"]!.ToString());
        Assert.Equal("月光电台", saved["title"]!.ToString());
        var afterTurn = turn.CreatedAtUtc.AddSeconds(-2);
        turn.CreatedAtUtc = afterTurn;
        turn.Activities.Add(new AgentActivity { Id = "confirmed", Name = "create_report", State = "Completed", Output = saved.ToJsonString() });
        await fixture.Context.Collection<AgentTurn>("agent_turns").InsertOneAsync(turn);
        Task<JsonNode> Read(string name, JsonObject body, string? requester = null, string? turnId = null, DateTime? asOf = null) =>
            tools.ReadAsync(requester ?? user.Id, name, body, asOf ?? afterTurn, default, turnId);
        var key = new JsonObject { ["reportId"] = id };
        Assert.Empty((await Read("list_reports", new()))["items"]!.AsArray());
        Assert.Equal(pageUrl, Assert.Single((await Read("list_reports", new() { ["type"] = "room" }, asOf: DateTime.UtcNow))["items"]!.AsArray())!["url"]!.ToString());
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(() => Read("read_report_status", key))).StatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(() => Read("read_report_status", key, outsider.Id, turn.Id))).StatusCode);
        var pending = await Read("read_report_status", key, turnId: turn.Id);
        Assert.False(pending["snapshotAvailable"]!.GetValue<bool>());
        Assert.Equal(pageUrl, pending["url"]!.ToString());
        var jobs = fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var job = await jobs.Find(j => j.Id == id).SingleAsync();
        job.Fingerprint = "published";
        job.State = "Completed";
        job.FinishedAtUtc = DateTime.UtcNow;
        var directory = await WriteSnapshotAsync(fixture, job);
        var input = new OperationsAnalyticsReportInput { ReportId = id, Query = job.ReportQuery!, Fingerprint = job.Fingerprint,
            TimeZone = "UTC", Sources = [new() { SessionId = session.Id }] };
        await JsonFiles.WriteAsync(Path.Combine(directory, "input.json"), input, default);
        await jobs.ReplaceOneAsync(j => j.Id == id, job);
        Assert.True((await Read("read_report_status", key, turnId: turn.Id))["snapshotAvailable"]!.GetValue<bool>());
        var lookup = await Read("read_report", new()
            { ["reportId"] = id, ["uid"] = "42", ["includePlatformSnapshots"] = true }, turnId: turn.Id);
        Assert.Equal("42", lookup["data"]!["uid"]!.GetValue<string>());
        Assert.Equal(pageUrl, lookup["url"]!.ToString());
        var membership = Assert.Single(lookup["data"]!["guardMemberships"]!.AsArray())!;
        Assert.Equal("123", membership["roomId"]!.GetValue<string>());
        Assert.Equal("Unavailable", membership["status"]!.GetValue<string>());
        Assert.Null(membership["accompanyDays"]);
        var guardArgs = new JsonObject { ["reportId"] = id, ["section"] = "guards" };
        var guards = await Read("read_report", guardArgs, turnId: turn.Id);
        var guardRoom = Assert.Single(guards["data"]!["items"]!.AsArray())!;
        Assert.Equal("123", guardRoom["roomId"]!.GetValue<string>());
        Assert.Equal(0, guardRoom["coveredUsers"]!.GetValue<int>());
        var unknown = guardRoom["groups"]!.AsArray().Single(group => group!["guardLevel"] is null)!;
        Assert.Equal(1, unknown["interactionUsers"]!.GetValue<int>());
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(() =>
            Read("read_report", guardArgs, outsider.Id, turn.Id))).StatusCode);
        var rank = await Read("read_report", new() { ["reportId"] = id, ["section"] = "users", ["rankBy"] = "Revenue" }, turnId: turn.Id);
        Assert.Equal("42", Assert.Single(rank["data"]!["items"]!.AsArray())!["uid"]!.GetValue<string>());
        var combination = await Read("read_report", new() { ["reportId"] = id, ["section"] = "combinations" }, turnId: turn.Id);
        Assert.Equal(1, combination["data"]!["total"]!.GetValue<int>());
        var next = await Read("read_report", new() { ["reportId"] = id, ["section"] = "combinations", ["page"] = 2 }, turnId: turn.Id);
        Assert.Empty(next["data"]!["items"]!.AsArray());
        Assert.Null(next["data"]!["nextPage"]);
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(() => Read("read_report", key))).StatusCode);
        var chat = new AgentConversation { Id = turn.ConversationId, OwnerId = user.Id };
        await fixture.Context.Collection<AgentConversation>("agent_conversations").InsertOneAsync(chat);
        turn.State = "Completed";
        turn.Draft = $"[月光电台运营报表]({pageUrl})";
        turn.ScopeTracked = true;
        turn.RequiredPermissions = AgentDataTools.PermissionsFor("read_report").ToArray();
        turn.SourceSessionIds = [session.Id];
        turn.Activities.Add(new AgentActivity { Name = "read_report", State = "Completed", Output = lookup.ToJsonString() });
        await fixture.Context.Collection<AgentTurn>("agent_turns").ReplaceOneAsync(t => t.Id == turn.Id, turn);
        using var owner = fixture.NewBrowser();
        using var recipient = fixture.NewBrowser();
        await owner.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        await recipient.LoginAsync(outsider.Email, HttpServerFixture.USER_PASSWORD);
        using var share = await owner.SendAsync(HttpMethod.Post, $"/api/agent/conversations/{chat.Id}/share-links",
            new { throughTurnId = turn.Id, allowUnprivilegedView = false, clientId = "report-share" });
        share.EnsureSuccessStatusCode();
        var token = (await share.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.ToString();
        var shared = (await recipient.Client.GetFromJsonAsync<JsonObject>("/api/agent/share-links/" + token))!;
        var transcript = Assert.Single(shared["turns"]!.AsArray())!;
        Assert.Equal(turn.Draft, transcript["draft"]!.ToString());
        Assert.All(transcript["activities"]!.AsArray(), activity => Assert.Null(activity!["output"]));
        Assert.Empty(shared["files"]!.AsArray());
        using var ownPreview = await owner.Client.GetAsync($"{REPORTS}/{id}?snapshot=true");
        ownPreview.EnsureSuccessStatusCode();
        Assert.True(ownPreview.Headers.CacheControl?.NoStore);
        using var privatePreview = await recipient.Client.GetAsync($"{REPORTS}/{id}?snapshot=true");
        Assert.Equal(HttpStatusCode.NotFound, privatePreview.StatusCode);
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(() => Read("read_report", key, turnId: turn.Id))).StatusCode);
    }

    private static OperationsAnalyticsJob Job(string ownerId, OperationsAnalyticsQuery query, string state, DateTime created) =>
        new()
        {
            OwnerId = ownerId, Kind = OperationsAnalyticsAssignment.BUILD_REPORT, State = state, CreatedAtUtc = created,
            Fingerprint = "historical-version", ReportScopeFingerprint = "old-source-version", ReportTimeZone = "UTC",
            ReportQuery = query, ReportRooms = [new() { Id = "123", Name = "月光电台", StreamerId = "room:123" }]
        };

    internal static async Task<string> WriteSnapshotAsync(HttpServerFixture fixture, OperationsAnalyticsJob job,
        DateTime? firstInteractionAtUtc = null, int schemaVersion = 1)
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
                SchemaVersion = schemaVersion,
                ReportId = job.Id, Fingerprint = job.Fingerprint, Query = job.ReportQuery!, TimeZone = job.ReportTimeZone!, CombinationCount = 1,
                Totals = metrics
            });
            await WriteEntryAsync(archive, "combinations/1.json",
                new[] { new OperationsAnalyticsCombination { RoomIds = ["123"], Users = 1, ObservedAmount = metrics.ObservedAmount } });
            await WriteEntryAsync(archive, "users/2a.json", new[]
            {
                new OperationsAnalyticsUserArtifact
                {
                    Detail = new()
                    {
                        Uid = "42", Metrics = metrics,
                        Rooms = [new() { RoomId = "123", Metrics = metrics, FirstInteractionAtUtc = firstInteractionAtUtc }]
                    }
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
