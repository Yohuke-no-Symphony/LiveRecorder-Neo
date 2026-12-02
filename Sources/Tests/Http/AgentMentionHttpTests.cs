using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证 Agent 候选目录、录像绑定与历史会话的可见范围。</summary>
public sealed class AgentMentionHttpTests
{
    [Fact]
    public void ModelUsesSelectedIdsInPlaceAndPreservesLiteralTextInSharedHistory()
    {
        const string QUESTION = "🌙 @同名 与 @同名 看 @歌回 的 @周报，原文 @同名";
        var turn = new AgentTurn
        {
            SharedCopy = true, Question = QUESTION, ModelQuestion = QUESTION,
            Mentions = [new("user", "9007199254740993", 3, 3), new("user", "9007199254740994", 9, 3),
                new("session", "recording-1", 15, 3), new("report", "report-2", 21, 3)],
            Guidance = ["@同名", "@同名", """{"uid":"unselected"}"""],
            GuidanceMentions = [[new("room", "123", 0, 3) { StreamerUid = "9007199254740995" }], [new("room", "456", 0, 3)], []]
        };

        var parts = AgentModelMessage.Question(turn)["parts"]!.AsArray();
        Assert.Equal(new[] { "🌙 ", " 与 ", " 看 ", " 的 ", "，原文 @同名" }, parts.OfType<JsonValue>().Select(part => part.GetValue<string>()));
        Assert.Equal("9007199254740993", parts[1]!["uid"]!.GetValue<string>());
        Assert.Equal("9007199254740994", parts[3]!["uid"]!.GetValue<string>());
        Assert.Equal("recording-1", parts[5]!["sessionId"]!.GetValue<string>());
        Assert.Equal("report-2", parts[7]!["reportId"]!.GetValue<string>());
        var updates = AgentModelMessage.Guidance(turn);
        Assert.Equal("123", updates[0]["parts"]![0]!["roomId"]!.GetValue<string>());
        Assert.Equal("9007199254740995", updates[0]["parts"]![0]!["streamerUid"]!.GetValue<string>());
        Assert.Equal("456", updates[1]["parts"]![0]!["roomId"]!.GetValue<string>());
        Assert.Null(updates[1]["parts"]![0]!["streamerUid"]);
        Assert.Equal(turn.Guidance[2], updates[2].GetValue<string>());
    }

    [MongoHttpFact]
    public async Task SearchesVisibleSessionsAndRoomsByKindAndResolvesTheRoomAvatar()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var user = await site.CreateUserAsync("session-reader@example.test");
        await site.Context.Collection<UserAccount>("users").UpdateOneAsync(u => u.Id == user.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        using var member = site.NewBrowser();
        await member.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        var room = new Streamer { RoomId = 3819, Name = "Moon", AvatarRelativePath = "mention-avatar.png" };
        Directory.CreateDirectory(site.StoragePath);
        byte[] avatar = [137, 80, 78, 71];
        await File.WriteAllBytesAsync(Path.Combine(site.StoragePath, room.AvatarRelativePath), avatar);
        var streamers = site.Context.Collection<Streamer>("streamers");
        await streamers.InsertOneAsync(room);
        var now = DateTime.UtcNow;
        var first = new BroadcastSession { Title = "Moon", StreamerId = room.Id, RoomId = room.RoomId, StartedAtUtc = now.AddDays(-1) };
        var second = new BroadcastSession { Title = first.Title, StreamerId = room.Id, RoomId = room.RoomId, StartedAtUtc = now.AddHours(-1) };
        var untitled = new BroadcastSession { StreamerId = room.Id, StartedAtUtc = now.AddHours(-3) };
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        await sessions.InsertManyAsync([first, second, untitled,
            new() { Title = first.Title, IsHidden = true }, new() { Title = first.Title, IsTrashed = true },
            new() { Title = first.Title, ProjectionReady = false }]);
        await site.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshRoomAsync(room, default);

        var recordings = await CandidatesAsync(member, "q=moon&kind=session");
        Assert.Equal(new[] { second.Id, first.Id }, recordings.Select(row => row!["id"]!.GetValue<string>()));
        foreach (var item in recordings)
        {
            Assert.Equal("session", item!["kind"]!.GetValue<string>());
            Assert.Equal(room.Name, item["streamerName"]!.GetValue<string>());
            Assert.True(item["startedAtUtc"]!.GetValue<DateTime>() < now);
        }
        var unnamed = Assert.Single(await CandidatesAsync(member, "kind=session&q=" + untitled.Id));
        Assert.Equal(untitled.Id, unnamed!["name"]!.GetValue<string>());
        Assert.Equal("3819", Assert.Single(await CandidatesAsync(member, "q=moon&kind=room"))!["id"]!.GetValue<string>());
        Assert.Equal(3, (await CandidatesAsync(member, "q=moon")).Count);
        using var audience = await member.Client.GetAsync("/api/agent/mentions?kind=user");
        Assert.Equal(HttpStatusCode.Forbidden, audience.StatusCode);
        using var invalid = await member.Client.GetAsync("/api/agent/mentions?kind=account");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        const string AVATAR_URL = "/api/rooms/3819/avatar";
        Assert.Equal(avatar, await member.Client.GetByteArrayAsync(AVATAR_URL));
        await streamers.UpdateOneAsync(s => s.Id == room.Id, Builders<Streamer>.Update.Set(s => s.IsMonitored, false));
        Assert.Equal(avatar, await member.Client.GetByteArrayAsync(AVATAR_URL));
        await sessions.UpdateManyAsync(s => s.StreamerId == room.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        using var retired = await member.Client.GetAsync(AVATAR_URL);
        Assert.Equal(HttpStatusCode.NotFound, retired.StatusCode);
    }

    [MongoHttpFact]
    public async Task SessionQuestionAndGuidanceBindRealSourcesAndRecheckVisibility()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var settings = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://agent.test/v1", Model = "bind-only", ApiKey = "test-key"
        });
        settings.EnsureSuccessStatusCode();
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        var room = new Streamer { Name = "歌回", RoomId = 3819, Uid = 9007199254740993 };
        await site.Context.Collection<Streamer>("streamers").InsertOneAsync(room);
        await site.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshRoomAsync(room, default);
        var first = new BroadcastSession { Title = room.Name, StreamerId = room.Id, RoomId = room.RoomId, StartedAtUtc = DateTime.UtcNow.AddDays(-1) };
        var second = new BroadcastSession { Title = first.Title, StartedAtUtc = DateTime.UtcNow.AddDays(-2) };
        await sessions.InsertManyAsync([first, second]);
        using var created = await site.Admin.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { });
        created.EnsureSuccessStatusCode();
        var chat = (await created.Content.ReadFromJsonAsync<AgentConversation>())!;
        var url = "/api/agent/conversations/" + chat.Id;
        const string QUESTION = "🌙 @歌回 和 @歌回";
        var references = new object[]
        {
            new { kind = "session", first.Id, start = 3, length = 3 },
            new { kind = "room", id = "3819", start = 9, length = 3, streamerUid = "999" }
        };
        using var sent = await site.Admin.SendAsync(HttpMethod.Post, url + "/turns",
            new { clientId = "first", question = QUESTION, mentions = references });
        sent.EnsureSuccessStatusCode();
        var turn = (await sent.Content.ReadFromJsonAsync<AgentTurn>())!;
        Assert.Equal(QUESTION, turn.Question);
        Assert.DoesNotContain("streamerUid", await sent.Content.ReadAsStringAsync());
        var store = site.App.Services.GetRequiredService<AgentConversationStore>();
        const int VERSION = AgentExecutionProtocol.FROZEN_PROMPTS_VERSION;
        async Task<(JsonNode Input, int Attempt, string Token)> ClaimAsync(string turnId)
        {
            var lease = JsonSerializer.SerializeToNode(await store.PollAsync("worker", VERSION, default), JsonFiles.Options)!;
            Assert.Equal(turnId, lease["jobId"]!.ToString());
            var attempt = lease["attempt"]!.GetValue<int>();
            var token = lease["lease"]!.GetValue<string>();
            var input = await store.InputAsync("worker", turnId, attempt, token, VERSION, default);
            return (JsonSerializer.SerializeToNode(input, JsonFiles.Options)!, attempt, token);
        }
        var (input, attempt, token) = await ClaimAsync(turn.Id);
        var parts = input["question"]!["parts"]!.AsArray();
        Assert.Equal(first.Id, parts[1]!["sessionId"]!.GetValue<string>());
        Assert.Equal("3819", parts[3]!["roomId"]!.GetValue<string>());
        Assert.Equal("9007199254740993", parts[3]!["streamerUid"]!.GetValue<string>());
        Assert.DoesNotContain(room.Name, parts.ToJsonString(JsonFiles.Options));
        Assert.Equal(QUESTION, input["titleQuestion"]!.ToString());
        var steerUrl = $"{url}/turns/{turn.Id}/steer";
        var guidance = new { text = "@歌回", mentions = new[] { new { kind = "session", second.Id, start = 0, length = 3 } } };
        await sessions.UpdateOneAsync(s => s.Id == second.Id, Builders<BroadcastSession>.Update.Set(s => s.IsTrashed, true));
        using var trashed = await site.Admin.SendAsync(HttpMethod.Post, steerUrl, guidance);
        Assert.Equal(HttpStatusCode.NotFound, trashed.StatusCode);
        await sessions.UpdateOneAsync(s => s.Id == second.Id, Builders<BroadcastSession>.Update.Set(s => s.IsTrashed, false));
        using var steered = await site.Admin.SendAsync(HttpMethod.Post, steerUrl, guidance);
        steered.EnsureSuccessStatusCode();
        var progress = JsonSerializer.SerializeToNode(await store.ProgressAsync("worker", turn.Id, attempt, token,
            new() { ["state"] = "Completed", ["guidanceCount"] = 1 }, default), JsonFiles.Options)!;
        Assert.Equal(second.Id, progress["guidance"]![0]!["parts"]![0]!["sessionId"]!.GetValue<string>());
        var stored = await site.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == turn.Id).SingleAsync();
        Assert.Equal(first.Id, JsonNode.Parse(stored.ModelQuestion)!["mentions"]![0]!["id"]!.ToString());
        Assert.Equal(second.Id, JsonNode.Parse(Assert.Single(stored.ModelGuidance))!["mentions"]![0]!["id"]!.ToString());
        Assert.Equal(new[] { first.Id, second.Id }.Order(), stored.SourceSessionIds.Order());
        Assert.Equal(second.Id, Assert.Single(Assert.Single(stored.GuidanceMentions)).Id);
        using var followUp = await site.Admin.SendAsync(HttpMethod.Post, url + "/turns", new { clientId = "follow-up", question = "继续" });
        followUp.EnsureSuccessStatusCode();
        var (nextInput, _, _) = await ClaimAsync((await followUp.Content.ReadFromJsonAsync<AgentTurn>())!.Id);
        var previous = Assert.Single(nextInput["history"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(input["question"], previous["question"]));
        Assert.True(JsonNode.DeepEquals(progress["guidance"], previous["operatorUpdates"]));

        Task<HttpResponseMessage> EditAsync(int start) => site.Admin.SendAsync(HttpMethod.Post, url + "/fork", new
        {
            clientId = "edit-location", mode = "edit", turnId = turn.Id, question = QUESTION,
            mentions = new[] { new { kind = "room", id = "3819", start, length = 3 } }
        });
        using var edited = await EditAsync(3);
        edited.EnsureSuccessStatusCode();
        using var retried = await EditAsync(3);
        retried.EnsureSuccessStatusCode();
        using var shifted = await EditAsync(9);
        Assert.Equal(HttpStatusCode.Conflict, shifted.StatusCode);

        await sessions.UpdateOneAsync(s => s.Id == second.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        using var hidden = await site.Admin.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [MongoHttpFact]
    public async Task ReportMentionSearchAndSendRespectOwnerSourceAndOperatingDates()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var settings = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://agent.test/v1", Model = "bind-only", ApiKey = "test-key"
        });
        settings.EnsureSuccessStatusCode();
        var users = site.Context.Collection<UserAccount>("users");
        var owner = await site.CreateUserAsync("report-mention@example.test");
        var rights = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS]);
        await users.UpdateOneAsync(u => u.Id == owner.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, rights));
        using var member = site.NewBrowser();
        await member.LoginAsync(owner.Email, HttpServerFixture.USER_PASSWORD);
        var session = new BroadcastSession { Title = "Moon" };
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        await sessions.InsertOneAsync(session);
        var reports = site.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        var range = new OperationsAnalyticsQuery { RoomIds = ["123"], StartDate = new(2026, 11, 1), EndDate = new(2026, 11, 7) };
        var report = new OperationsAnalyticsJob { OwnerId = owner.Id, Kind = OperationsAnalyticsAssignment.BUILD_REPORT,
            Title = "周报", State = "Completed", ReportQuery = range, ReportRooms = [new() { Id = "123", Name = "Moon" }] };
        await reports.InsertManyAsync([report,
            new() { OwnerId = "other", Kind = report.Kind, Title = report.Title, ReportQuery = range },
            new() { OwnerId = owner.Id, Kind = report.Kind, Title = report.Title, ReportQuery = range, State = "Deleted" }]);
        var path = site.App.Services.GetRequiredService<OperationsAnalyticsIndexStore>().ReportInputPath(report);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new OperationsAnalyticsReportInput
        {
            ReportId = report.Id, Query = range, Fingerprint = report.Fingerprint, Sources = [new() { SessionId = session.Id }]
        }, JsonFiles.Options));
        const string name = "周报 · 2026-11-01 – 2026-11-07";
        foreach (var query in new[] { "", "Moon", "123", "2026-11-04", report.Id, Uri.EscapeDataString("周报") })
        {
            var result = Assert.Single(await CandidatesAsync(member, "kind=report&q=" + query));
            Assert.Equal(report.Id, result!["id"]!.ToString());
            Assert.Equal(name, result["name"]!.ToString());
        }
        Assert.Empty(await CandidatesAsync(site.Admin, "kind=report&q=" + report.Id));
        using var created = await member.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { });
        var chat = (await created.Content.ReadFromJsonAsync<AgentConversation>())!;
        var turns = $"/api/agent/conversations/{chat.Id}/turns";
        var reference = new { kind = "report", id = report.Id, start = 0, length = name.Length + 1 };
        using var foreignChat = await site.Admin.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { });
        var foreignId = (await foreignChat.Content.ReadFromJsonAsync<AgentConversation>())!.Id;
        using var foreign = await site.Admin.SendAsync(HttpMethod.Post, $"/api/agent/conversations/{foreignId}/turns",
            new { clientId = "foreign", question = "@" + name, mentions = new[] { reference } });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var forged = await member.SendAsync(HttpMethod.Post, turns,
            new { clientId = "wrong-label", question = "@月报" + name[2..], mentions = new[] { reference } });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var sent = await member.SendAsync(HttpMethod.Post, turns,
            new { clientId = "report", question = "@" + name, mentions = new[] { reference } });
        sent.EnsureSuccessStatusCode();
        var turn = (await sent.Content.ReadFromJsonAsync<AgentTurn>())!;
        var saved = await site.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == turn.Id).SingleAsync();
        Assert.Equal(session.Id, Assert.Single(saved.SourceSessionIds));
        Assert.Equal(report.Id, JsonNode.Parse(saved.ModelQuestion)!["mentions"]![0]!["id"]!.ToString());
        var guidance = new { text = "@" + name, mentions = new[] { reference } };
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        using var hidden = await member.SendAsync(HttpMethod.Post, turns + "/" + turn.Id + "/steer", guidance);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        var basic = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS]);
        await users.UpdateOneAsync(u => u.Id == owner.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, basic));
        using var forbidden = await member.Client.GetAsync("/api/agent/mentions?kind=report");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private static async Task<JsonArray> CandidatesAsync(HttpBrowser member, string query)
    {
        var page = await member.Client.GetFromJsonAsync<JsonObject>("/api/agent/mentions?" + query);
        return page!["items"]!.AsArray();
    }
}
