using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentDataHttpTests
{
    [MongoHttpFact]
    public async Task MigratesReportTurnsPermissionsModelsAndNodesOnce()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var owner = await fixture.CreateUserAsync("old-chat@example.test");
        var reader = await fixture.CreateUserAsync("old-reader@example.test");
        var users = fixture.Context.Collection<UserAccount>("users");
        await users.UpdateOneAsync(value => value.Id == owner.Id, Builders<UserAccount>.Update.Set(value => value.Permissions,
            new PermissionSet([PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.GENERATE_ANALYTICS])));
        var oldRoom = new OperationsAnalyticsJob
        {
            Kind = OperationsAnalyticsAssignment.BUILD_REPORT, OwnerId = owner.Id, Title = "周报", State = "Completed",
            ReportRooms = [new() { Id = "900", Name = "主播甲" }], ReportQuery = new() { RoomIds = ["900"] }
        };
        await fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).InsertOneAsync(oldRoom);
        var complete = new AiAnalysisJob
        {
            Purpose = AiJobPurposes.OPERATIONS_QUESTION, OwnerId = owner.Id, OperationsReportId = oldRoom.Id,
            OperationsQuestion = new() { Question = "互动最多的是谁？" }, OperationsOriginalQuestion = "互动最多的是谁？",
            OperationsUserAliases = [new("[[user:0123456789abcdef]]", "42", "观众乙")], State = "Completed",
            Result = new() { OperationsAnswer = new() { Text = "[[room:1]] 的 [[user:0123456789abcdef]]。" } }
        };
        var waiting = new AiAnalysisJob
        {
            Purpose = AiJobPurposes.OPERATIONS_QUESTION, OwnerId = owner.Id, OperationsReportId = oldRoom.Id,
            OperationsQuestion = new() { Question = "继续" }, State = "AwaitingReply"
        };
        var retainedAnalysis = new AiAnalysisJob { Purpose = AiJobPurposes.ANALYSIS, OwnerId = owner.Id, State = "Completed" };
        await fixture.Context.Collection<AiAnalysisJob>("ai_analysis_jobs").InsertManyAsync([complete, waiting, retainedAnalysis]);
        var node = new TranscodeWorker { Kind = "AI", SecretHash = "opaque-hash", ConfigurationRevision = 9, AppliedConfigurationRevision = 9,
            Capabilities = new() { AiExecutionVersion = 6 }, Configuration = new() { TempDirectory = "/worker/tmp" } };
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(node);
        var config = JsonNode.Parse(await File.ReadAllTextAsync(fixture.ConfigFile))!.AsObject();
        config.Remove("agent");
        config.Remove("modelProviders");
        config["ai"]!["model"] = "old-model";
        await File.WriteAllTextAsync(fixture.ConfigFile, config.ToJsonString(JsonFiles.Options));
        await fixture.Context.Collection<BsonDocument>("schema_migrations").UpdateOneAsync(new BsonDocument("_id", "server"),
            Builders<BsonDocument>.Update.Set("Version", "0.2"));
        await fixture.RestartAsync();

        var migrated = await fixture.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == complete.Id).SingleAsync();
        var member = fixture.NewBrowser();
        await member.LoginAsync(owner.Email, HttpServerFixture.USER_PASSWORD);
        var lookup = await member.Client.GetFromJsonAsync<JsonObject>($"/api/agent/legacy/{complete.Id}");
        Assert.Equal(migrated.ConversationId, lookup!["conversationId"]!.GetValue<string>());
        var page = await member.Client.GetFromJsonAsync<JsonObject>($"/api/agent/conversations/{migrated.ConversationId}");
        Assert.Equal(2, page!["turns"]!.AsArray().Count);
        Assert.Equal("主播甲 的 观众乙。", migrated.Draft);
        Assert.Contains("0123456789abcdef", migrated.LegacyJson);
        Assert.True(await fixture.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == waiting.Id &&
            t.ConversationId == migrated.ConversationId && t.State == "Interrupted").AnyAsync());
        Assert.Single(await fixture.Context.Collection<AiAnalysisJob>("ai_analysis_jobs").Find(FilterDefinition<AiAnalysisJob>.Empty).ToListAsync());
        var credential = await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").Find(n => n.Id == node.Id).SingleAsync();
        Assert.Equal(("Analytics", 10, 0, "opaque-hash", "/worker/tmp"), (credential.Kind, credential.ConfigurationRevision,
            credential.Capabilities.AiExecutionVersion, credential.SecretHash, credential.Configuration.TempDirectory));
        Assert.Contains(PermissionIds.AGENT_USE, (await fixture.Context.Collection<UserAccount>("users").Find(u => u.Id == owner.Id).SingleAsync()).Permissions);
        Assert.DoesNotContain(PermissionIds.AGENT_USE, (await fixture.Context.Collection<UserAccount>("users").Find(u => u.Id == reader.Id).SingleAsync()).Permissions);
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var settings = (await fixture.Admin.Client.GetFromJsonAsync<AiSettings>("/api/settings/agent"))!;
        Assert.Equal("old-model", settings.Model);
        settings.Provider = "Custom";
        settings.BaseUrl = "http://agent.test/v1";
        settings.Model = "independent-model";
        settings.ApiKey = "test-credential";
        using var save = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", settings);
        save.EnsureSuccessStatusCode();
        var result = await fixture.Admin.Client.GetFromJsonAsync<ServerSettings>("/api/settings", JsonFiles.Options);
        Assert.Equal("old-model", result!.Ai.Model);
        Assert.Equal("", result.Agent.ApiKey);
        Assert.True(result.Agent.HasApiKey);
        await fixture.RestartAsync();
        Assert.Equal(2, await fixture.Context.Collection<AgentTurn>("agent_turns").CountDocumentsAsync(FilterDefinition<AgentTurn>.Empty));
        Assert.Equal(1, await fixture.Context.Collection<AgentConversation>("agent_conversations").CountDocumentsAsync(FilterDefinition<AgentConversation>.Empty));
    }

    [MongoHttpFact]
    public async Task ReplaysApprovedClipAndHighlightWritesWithoutCreatingDuplicateJobs()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var user = await fixture.CreateUserAsync("approver@example.test");
        var permissions = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS,
            PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.VIEW_ANALYTICS, PermissionIds.GENERATE_ANALYTICS, PermissionIds.GENERATE_LIVE_MARKERS, PermissionIds.CREATE_CLIPS]);
        await fixture.Context.Collection<UserAccount>("users").UpdateOneAsync(u => u.Id == user.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, permissions));
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var settings = (await fixture.Admin.Client.GetFromJsonAsync<ServerSettings>("/api/settings", JsonFiles.Options))!;
        settings.Ai = new() { Enabled = true, Provider = "Custom", BaseUrl = "http://127.0.0.1:1", Model = "queue-only", ApiKey = "test-key" };
        using var configured = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", settings);
        configured.EnsureSuccessStatusCode();
        var start = DateTime.UtcNow.AddHours(-1);
        var session = new BroadcastSession
        {
            DirectoryPath = "agent-actions", StartedAtUtc = start, EndedAtUtc = start.AddMinutes(1), State = "Completed", HasDanmu = true
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(new()
        {
            SessionId = session.Id, RelativePath = "recording.flv", DurationMs = 60000, CommittedBytes = 64, IsClosed = true
        });
        await using (var writer = new SessionEventWriter(Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕")))
        {
            await writer.WriteAsync(new() { OffsetMs = 1000, Text = "业务操作证据" });
        }
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        foreach (var name in new[] { "create_clip", "create_highlights" })
        {
            var args = new JsonObject { ["sessionId"] = session.Id };
            if (name == "create_clip")
            {
                args["startMs"] = 0d;
                args["endMs"] = 3000d;
            }
            var writes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                tools.ExecuteApprovedAsync(user.Id, "approval-" + name, name, args, CancellationToken.None)));
            Assert.Equal(writes[0]["jobId"]!.GetValue<string>(), writes[1]["jobId"]!.GetValue<string>());
            Assert.Equal(session.Id, Assert.Single(writes[0]["sourceSessionIds"]!.AsArray())!.GetValue<string>());
        }
        Assert.Equal(1, await fixture.Context.Collection<MediaJob>("jobs").CountDocumentsAsync(job => job.OwnerId == user.Id));
        Assert.Equal(1, await fixture.Context.Collection<AiAnalysisJob>("ai_analysis_jobs").CountDocumentsAsync(job => job.OwnerId == user.Id));
    }

    [MongoHttpFact]
    public async Task ReadsPagedStreamAnalyticsAndOriginalHotspotChatFromOneAuthorizedArchive()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var user = await fixture.CreateUserAsync("stream-viewer@example.test");
        var accounts = fixture.Context.Collection<UserAccount>("users");
        var rights = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.VIEW_ANALYTICS]);
        await accounts.UpdateOneAsync(u => u.Id == user.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, rights));
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var session = new BroadcastSession { StartedAtUtc = DateTime.UtcNow.AddHours(-2), DirectoryPath = "session-metrics", RoomId = 713 };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        var archive = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕", "事件.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        string Row(int n, double offset) => JsonSerializer.Serialize(new RecordedEventEnvelope
        {
            Sequence = n, EventId = "msg-" + n, OffsetMs = offset, Kind = "Danmu", Text = "调查 " + n,
            UserId = (1000 + n).ToString(), UserName = "观众" + n, ReceivedAtUtc = session.StartedAtUtc.AddMilliseconds(offset)
        }, JsonFiles.Options);
        await File.WriteAllLinesAsync(archive, Enumerable.Range(1, 70).Select(i => Row(i, i * 60000d + 10)));
        var now = DateTime.UtcNow;
        Task<JsonNode> Read(string section, int page = 1) => tools.ReadAsync(user.Id, "read_session_analytics",
            new JsonObject { ["sessionId"] = session.Id, ["section"] = section, ["page"] = page }, now, default);
        var summary = await Read("summary");
        Assert.Equal(70, summary["data"]!["activeUsers"]!.GetValue<int>());
        Assert.Equal(70, summary["data"]!["danmuCount"]!.GetValue<int>());
        Assert.Null(summary["data"]!["online"]!["average"]);
        var first = await Read("users");
        var second = await Read("users", 2);
        Assert.Equal(2, first["data"]!["nextPage"]!.GetValue<int>());
        Assert.Equal(32, second["data"]!["items"]!.AsArray().Count);
        Assert.NotEqual(first["data"]!["items"]![0]!["userId"]!.ToString(), second["data"]!["items"]![0]!["userId"]!.ToString());
        await File.AppendAllTextAsync(archive, Row(71, 60001) + "\n");
        Assert.Equal(70, (await Read("summary"))["data"]!["danmuCount"]!.GetValue<int>());
        Assert.NotEmpty((await Read("minutes", 2))["data"]!["items"]!.AsArray());
        var hotspot = (await Read("hotspots"))["data"]!["items"]![0]!;
        var window = await tools.ReadAsync(user.Id, "read_events", new JsonObject { ["sessionId"] = session.Id,
            ["startMs"] = hotspot["fromMs"]!.GetValue<double>(), ["endMs"] = hotspot["toMs"]!.GetValue<double>() }, now, default);
        var evidence = window["items"]![0]!["evidenceId"]!.GetValue<string>();
        var exact = await tools.ReadAsync(user.Id, "read_evidence", new JsonObject { ["evidenceId"] = evidence }, now, default);
        Assert.StartsWith("调查", exact["item"]!["text"]!.ToString());
        Assert.StartsWith($"/archives/live/{session.Id}?at=", exact["url"]!.ToString());
        var playback = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "create_playback_link",
            new() { ["sessionId"] = session.Id, ["offsetMs"] = 1000 }, now, default));
        Assert.Equal(403, playback.StatusCode);
        await accounts.UpdateOneAsync(u => u.Id == user.Id, Builders<UserAccount>.Update.Set(u => u.Permissions,
            new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        Assert.Equal(403, (await Assert.ThrowsAsync<InfrastructureException>(() => Read("minutes"))).StatusCode);
        Assert.DoesNotContain(AgentDataTools.Describe(), tool => tool!["function"]!["name"]!.ToString() == "create_analysis");
    }

    [MongoHttpFact]
    public async Task FiltersViewerAndStreamerByTheirExactAccountUids()
    {
        const string VIEWER_UID = "9007199254740993";
        const string SIMILAR_UID = "19007199254740993";
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var owner = await fixture.CreateUserAsync("uid-query@example.test", role: "Admin");
        var streamer = new Streamer { Uid = 721, RoomId = 41, Name = "同名主播" };
        var other = new Streamer { Uid = 1721, RoomId = 721, Name = streamer.Name };
        await fixture.Context.Collection<Streamer>("streamers").InsertManyAsync([streamer, other]);
        var start = DateTime.UtcNow.AddHours(-1);
        var session = new BroadcastSession
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, StartedAtUtc = start, DirectoryPath = "uid-query"
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertManyAsync([session,
            new() { StreamerId = other.Id, RoomId = other.RoomId, StartedAtUtc = start, DirectoryPath = "other-streamer" },
            new() { StreamerId = streamer.Id, RoomId = session.RoomId, StartedAtUtc = start, IsHidden = true },
            new() { StreamerId = streamer.Id, RoomId = session.RoomId, StartedAtUtc = start.AddDays(1) }]);
        await using (var writer = new SessionEventWriter(Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕")))
        {
            await writer.WriteAsync(new() { OffsetMs = 1000, UserId = VIEWER_UID, UserName = "同名观众", Text = "甲" });
            await writer.WriteAsync(new() { OffsetMs = 2000, UserId = SIMILAR_UID, UserName = "同名观众", Text = "乙" });
        }
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var asOfUtc = DateTime.UtcNow;
        Task<JsonNode> ReadAsync(string name, JsonObject args) => tools.ReadAsync(owner.Id, name, args, asOfUtc, default);

        var recordings = await ReadAsync("list_sessions", new() { ["streamerUid"] = "721" });
        Assert.Equal(session.Id, Assert.Single(recordings["items"]!.AsArray())!["id"]!.GetValue<string>());
        var wrongRoom = await ReadAsync("list_sessions", new() { ["streamerUid"] = "721", ["roomId"] = "721" });
        Assert.Empty(wrongRoom["items"]!.AsArray());
        var unknown = await ReadAsync("list_sessions", new() { ["streamerUid"] = "72" });
        Assert.Empty(unknown["items"]!.AsArray());

        foreach (var query in new[] { "同名", VIEWER_UID })
        {
            var discovery = await ReadAsync("search_audience", new() { ["streamerUid"] = "721", ["query"] = query });
            Assert.Equal(2, discovery["total"]!.GetValue<int>());
        }
        var subject = new JsonObject { ["streamerUid"] = "721", ["uid"] = VIEWER_UID };
        var exact = await ReadAsync("search_audience", subject);
        var viewer = Assert.Single(exact["items"]!.AsArray());
        Assert.Equal(VIEWER_UID, viewer!["uid"]!.GetValue<string>());
        Assert.Equal(session.Id, Assert.Single(exact["sourceSessionIds"]!.AsArray())!.GetValue<string>());
        var metrics = await ReadAsync("read_statistics", subject);
        Assert.Equal(1L, metrics["danmuCount"]!.GetValue<long>());
        Assert.Equal(session.Id, Assert.Single(metrics["sourceSessionIds"]!.AsArray())!.GetValue<string>());
        var wrongScope = await ReadAsync("search_audience", new() { ["streamerUid"] = "1721", ["uid"] = VIEWER_UID });
        Assert.Empty(wrongScope["items"]!.AsArray());
        var invalid = await Assert.ThrowsAsync<InfrastructureException>(() =>
            ReadAsync("search_audience", new() { ["uid"] = "同名观众" }));
        Assert.Equal(400, invalid.StatusCode);
    }

    [MongoHttpFact]
    public async Task PinsLiveArchiveAcrossAppendAndSeparatesUsersAndRights()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var user = await fixture.CreateUserAsync("operator@example.test");
        var permissions = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS,
            PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.VIEW_OPERATIONS_ANALYTICS]);
        var accounts = fixture.Context.Collection<UserAccount>("users");
        await accounts.UpdateOneAsync(u => u.Id == user.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, permissions));
        var streamer = new Streamer { RoomId = 123, Name = "主播甲" };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        var session = new BroadcastSession
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, Title = "午间歌回",
            DirectoryPath = "agent-trace", StartedAtUtc = DateTime.UtcNow.AddHours(-1)
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        var path = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕", "事件.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        static string Line(long seq, string uid, string text, string name = "同名") => JsonSerializer.Serialize(new RecordedEventEnvelope
        {
            Sequence = seq, OffsetMs = seq * 1000, UserId = uid, UserName = name, Text = text, Kind = "Danmu"
        }, JsonFiles.Options) + "\n";
        await File.WriteAllTextAsync(path, Line(1, "42", "甲的内容") + Line(2, "43", "乙的内容"));
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var now = DateTime.UtcNow;
        var ct = CancellationToken.None;
        var args = new JsonObject { ["sessionId"] = session.Id, ["uid"] = "42" };
        var listed = await tools.ReadAsync(user.Id, "list_sessions", new JsonObject { ["sessionId"] = session.Id }, now, ct);
        var recording = Assert.Single(listed["items"]!.AsArray());
        Assert.Equal("主播甲", recording!["streamerName"]!.GetValue<string>());
        Assert.Equal("午间歌回", recording["title"]!.GetValue<string>());
        Assert.Equal("123", recording["roomId"]!.GetValue<string>());
        Assert.Equal(new DateTimeOffset(session.StartedAtUtc).ToUnixTimeMilliseconds(),
            new DateTimeOffset(recording["startedAtUtc"]!.GetValue<DateTime>()).ToUnixTimeMilliseconds());
        var page = await tools.ReadAsync(user.Id, "read_events", args, now, ct);
        Assert.True(JsonNode.DeepEquals(recording, Assert.Single(page["recordings"]!.AsArray())));
        var first = Assert.Single(page["items"]!.AsArray());
        Assert.Equal("甲的内容", first!["text"]!.GetValue<string>());
        var evidence = new JsonObject { ["evidenceId"] = first["evidenceId"]!.GetValue<string>() };
        await File.AppendAllTextAsync(path, Line(3, "42", "之后追加", "新昵称"));
        Assert.Single((await tools.ReadAsync(user.Id, "read_events", args, now, ct))["items"]!.AsArray());
        var original = await tools.ReadAsync(user.Id, "read_evidence", evidence, now, ct);
        Assert.Equal("甲的内容", original["item"]!["text"]!.GetValue<string>());
        Assert.Equal(1000, original["item"]!["offsetMs"]!.GetValue<double>());
        var playback = await tools.ReadAsync(user.Id, "create_playback_link", evidence, now, ct);
        Assert.Equal($"/sessions/{session.Id}?at=1000&event=1&revision={session.MediaRevision}", playback["url"]!.GetValue<string>());
        var seek = new JsonObject { ["sessionId"] = session.Id, ["offsetMs"] = 999.75 };
        Assert.Equal($"/sessions/{session.Id}?at=999", (await tools.ReadAsync(user.Id, "create_playback_link", seek, now, ct))["url"]!.GetValue<string>());
        seek["offsetMs"] = TimeSpan.FromHours(2).TotalMilliseconds;
        await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "create_playback_link", seek, now, ct));
        var grouped = new BroadcastSession
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, StartedAtUtc = session.StartedAtUtc, DirectoryPath = "grouped",
            MediaRevision = 2, EventSources = [
                new() { DirectoryPath = session.DirectoryPath, StartOffsetMs = 0 },
                new() { DirectoryPath = session.DirectoryPath, StartOffsetMs = 5000 }
            ]
        };
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(grouped);
        var groupTime = DateTime.UtcNow.AddMilliseconds(1);
        var groupPage = await tools.ReadAsync(user.Id, "read_events", new() { ["sessionId"] = grouped.Id }, groupTime, ct);
        var secondSource = groupPage["items"]!.AsArray().Single(item => item!["offsetMs"]!.GetValue<double>() == 6000);
        var groupArgs = new JsonObject { ["evidenceId"] = secondSource!["evidenceId"]!.GetValue<string>() };
        var groupedLink = await tools.ReadAsync(user.Id, "create_playback_link", groupArgs, groupTime, ct);
        Assert.Equal($"/sessions/{grouped.Id}?at=6000&event=2000000000001&revision=2", groupedLink["url"]!.GetValue<string>());
        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(s => s.Id == grouped.Id,
            Builders<BroadcastSession>.Update.Inc(s => s.MediaRevision, 1));
        var stale = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "create_playback_link", groupArgs, groupTime, ct));
        Assert.Equal(409, stale.StatusCode);
        Assert.True(JsonNode.DeepEquals(recording, Assert.Single(original["recordings"]!.AsArray())));
        var metrics = await tools.ReadAsync(user.Id, "read_statistics", args, now, ct);
        Assert.Equal(1, metrics["danmuCount"]!.GetValue<long>());
        Assert.True(JsonNode.DeepEquals(recording, Assert.Single(metrics["recordings"]!.AsArray())));
        var indexer = fixture.App.Services.GetRequiredService<AgentIdentityIndexer>();
        await indexer.RefreshSessionAsync(session.Id, ct);
        var archiveReads = indexer.ArchiveReads;
        var candidates = (await tools.MentionsAsync(user.Id, "同名", ct))["items"]!.AsArray();
        Assert.Equal(new[] { "42", "43" }, candidates.Select(item => item!["id"]!.GetValue<string>()).ToArray());
        var renamed = (await tools.MentionsAsync(user.Id, "新昵称", ct))["items"]!.AsArray();
        Assert.Equal("42", Assert.Single(renamed)!["id"]!.GetValue<string>());
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var configured = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://agent.test/v1", Model = "bind-only-model", ApiKey = "test-key"
        });
        configured.EnsureSuccessStatusCode();
        var member = fixture.NewBrowser();
        await member.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        using var chat = await member.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { title = "身份绑定" });
        chat.EnsureSuccessStatusCode();
        var conversation = (await chat.Content.ReadFromJsonAsync<AgentConversation>())!;
        var endpoint = $"/api/agent/conversations/{conversation.Id}/turns";
        var mention = new { kind = "user", id = "42", start = 0, length = 3 };
        using var send = await member.SendAsync(HttpMethod.Post, endpoint, new { clientId = "old-name", question = "@同名 谁？", mentions = new[] { mention } });
        send.EnsureSuccessStatusCode();
        var turn = (await send.Content.ReadFromJsonAsync<AgentTurn>())!;
        using var forged = await member.SendAsync(HttpMethod.Post, endpoint, new
        {
            clientId = "forged-id", question = "@新昵称 谁？", mentions = new[] { new { kind = "user", id = "43", start = 0, length = 4 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var steer = await member.SendAsync(HttpMethod.Post, endpoint + "/" + turn.Id + "/steer",
            new { text = "@新昵称", mentions = new[] { new { kind = "user", id = "42", start = 0, length = 4 } } });
        steer.EnsureSuccessStatusCode();
        var stored = await fixture.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == turn.Id).SingleAsync();
        Assert.Equal("42", JsonNode.Parse(stored.ModelQuestion)!["mentions"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("新昵称", JsonNode.Parse(Assert.Single(stored.ModelGuidance))!["mentions"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(archiveReads, indexer.ArchiveReads);
        var pinned = await tools.ReadAsync(user.Id, "read_events", args, stored.CreatedAtUtc, ct, stored.Id);
        var snapshotId = pinned["sourceId"]!.GetValue<string>();
        await fixture.Context.Collection<AgentTurn>("agent_turns").UpdateOneAsync(t => t.Id == stored.Id,
            Builders<AgentTurn>.Update.Set(t => t.State, "Completed"));
        using var fork = await member.SendAsync(HttpMethod.Post, $"/api/agent/conversations/{conversation.Id}/fork",
            new { clientId = "shared-archive-branch", mode = "fork", turnId = stored.Id });
        fork.EnsureSuccessStatusCode();
        var branch = (await fork.Content.ReadFromJsonAsync<AgentConversation>())!;
        using var firstDelete = await member.SendAsync(HttpMethod.Delete, $"/api/agent/conversations/{conversation.Id}");
        firstDelete.EnsureSuccessStatusCode();
        var snapshots = fixture.Context.Collection<BsonDocument>("agent_source_snapshots");
        Assert.True(await snapshots.Find(new BsonDocument("_id", snapshotId)).AnyAsync());
        using var lastDelete = await member.SendAsync(HttpMethod.Delete, $"/api/agent/conversations/{branch.Id}");
        lastDelete.EnsureSuccessStatusCode();
        Assert.False(await snapshots.Find(new BsonDocument("_id", snapshotId)).AnyAsync());
        var lateRead = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "read_events", args, stored.CreatedAtUtc, ct, stored.Id));
        Assert.Equal(404, lateRead.StatusCode);
        var reportArgs = new JsonObject { ["roomIds"] = new JsonArray("123"), ["startDate"] = "2026-01-15", ["endDate"] = "2026-01-16" };
        var created = await tools.ExecuteApprovedAsync(user.Id, "approved-action", "create_report", reportArgs, ct);
        var replay = await tools.ExecuteApprovedAsync(user.Id, "approved-action", "create_report", reportArgs, ct);
        Assert.Equal(created["reportId"]!.GetValue<string>(), replay["reportId"]!.GetValue<string>());
        await accounts.UpdateOneAsync(u => u.Id == user.Id, Builders<UserAccount>.Update.Set(u => u.Permissions,
            new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        var denied = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "read_statistics", args, now, ct));
        Assert.Equal(403, denied.StatusCode);
        var deniedEvidence = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "read_evidence", evidence, now, ct));
        Assert.Equal(403, deniedEvidence.StatusCode);
        await accounts.UpdateOneAsync(u => u.Id == user.Id, Builders<UserAccount>.Update.Set(u => u.Permissions,
            new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_LIVE_ARCHIVES])));
        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(s => s.Id == session.Id,
            Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        var hidden = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "read_evidence", evidence, now, ct));
        Assert.Equal(404, hidden.StatusCode);
        var hiddenLink = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "create_playback_link", evidence, now, ct));
        Assert.Equal(404, hiddenLink.StatusCode);
        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(s => s.Id == session.Id,
            Builders<BroadcastSession>.Update.Set(s => s.IsHidden, false).Set(s => s.ArchiveState, SessionArchiveState.Purged));
        await tools.RecheckSourcesAsync(user.Id, [PermissionIds.AGENT_USE, PermissionIds.VIEW_LIVE_ARCHIVES], [session.Id], ct);
        var removed = await Assert.ThrowsAsync<InfrastructureException>(() => tools.ReadAsync(user.Id, "read_evidence", evidence, now, ct));
        Assert.Equal(404, removed.StatusCode);
    }
}
