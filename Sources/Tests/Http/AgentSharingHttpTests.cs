using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Yohuke.LiveRecorder.Agent;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>用真实账号、HTTP 和 MongoDB 验证分享的发布边界和独立副本。</summary>
public sealed class AgentSharingHttpTests
{
    [MongoHttpFact]
    public async Task SnapshotCanBeRevokedWithoutRevokingRecipientsFork()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var account = await site.CreateUserAsync("shared-viewer@example.test");
        var users = site.Context.Collection<UserAccount>("users");
        var permissions = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_ANALYTICS]);
        await users.UpdateOneAsync(u => u.Id == account.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, permissions));
        using var viewer = site.NewBrowser();
        await viewer.LoginAsync(account.Email, HttpServerFixture.USER_PASSWORD);
        var choices = await site.Admin.Client.GetFromJsonAsync<JsonArray>("/api/agent/recipients?q=" + account.Id);
        Assert.Equal(account.Id, Assert.Single(choices!)!["id"]!.ToString());
        var chat = await Json(site.Admin, HttpMethod.Post, "/api/agent/conversations", new { title = "归档" });
        var id = chat["id"]!.ToString();
        var conversations = site.Context.Collection<AgentConversation>("agent_conversations");
        var original = await conversations.Find(c => c.Id == id).SingleAsync();
        await conversations.UpdateOneAsync(c => c.Id == id, Builders<AgentConversation>.Update.Set(c => c.RequiredPermissions, [PermissionIds.VIEW_ANALYTICS]));
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        var session = new BroadcastSession { ProjectionReady = true };
        await sessions.InsertOneAsync(session);
        await conversations.UpdateOneAsync(c => c.Id == id, Builders<AgentConversation>.Update.Set(c => c.SourceSessionIds, [session.Id]));
        var turn = new AgentTurn
        {
            ScopeTracked = true, RequiredPermissions = [PermissionIds.VIEW_ANALYTICS], SourceSessionIds = [session.Id],
            ConversationId = id, OwnerId = original.OwnerId, Question = "观众", Draft = "有 42 位观众",
            Guidance = ["只看昨天"], GuidanceOffsets = [0], GuidanceActivityCounts = [1],
            LegacyJson = "raw-private-transcript", State = "Completed",
            Activities = [new AgentActivity { Name = "read_statistics", Arguments = "private-tool-args", Output = "private-tool-output", State = "Completed" }]
        };
        var turns = site.Context.Collection<AgentTurn>("agent_turns");
        await turns.InsertOneAsync(turn);
        var digest = Digest("uid,count\n42,1");
        var file = new AgentArtifact { OwnerId = original.OwnerId, ConversationId = id, TurnId = turn.Id, Size = 14,
            Name = "example.csv", ContentType = "text/csv", Sha256 = digest };
        const string report = "<title>观众</title><p>Audience total: 42</p>";
        var html = new AgentArtifact
        {
            OwnerId = original.OwnerId, ConversationId = id, TurnId = turn.Id, Size = Encoding.UTF8.GetByteCount(report),
            Name = "audience.html", ContentType = AgentArtifact.HTML_CONTENT_TYPE, Sha256 = Digest(report)
        };
        var directory = Path.Combine(site.DataDirectory, "agent", "files", Digest(original.OwnerId));
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, digest), "uid,count\n42,1");
        await File.WriteAllTextAsync(Path.Combine(directory, html.Sha256), report);
        await site.Context.Collection<AgentArtifact>("agent_artifacts").InsertManyAsync([file, html]);
        var url = "/api/agent/conversations/" + id;
        var grant = url + "/shares/" + account.Id;
        await Ok(site.Admin, HttpMethod.Put, grant, new { throughTurnId = turn.Id });
        var inbox = await viewer.Client.GetFromJsonAsync<JsonObject>("/api/agent/shares");
        var shareId = Assert.Single(inbox!["items"]!.AsArray())!["id"]!.ToString();
        var shareUrl = "/api/agent/shares/" + shareId;
        var page = (await viewer.Client.GetFromJsonAsync<JsonObject>(shareUrl))!;
        var version = page["revision"]!.ToString();
        Assert.Equal(1, page["turns"]![0]!["guidanceActivityCounts"]![0]!.GetValue<int>());
        Assert.DoesNotContain("private-tool", page.ToJsonString());
        Assert.DoesNotContain("raw-private-transcript", page.ToJsonString());
        var download = shareUrl + "/artifacts/" + html.Id;
        using var sharedHtml = await viewer.Client.GetAsync(download);
        Assert.Equal("attachment", sharedHtml.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(report, await sharedHtml.Content.ReadAsStringAsync());

        await turns.UpdateOneAsync(t => t.Id == turn.Id, Builders<AgentTurn>.Update.Set(t => t.Draft, "原会话已更新"));
        var future = new AgentTurn { ConversationId = id, OwnerId = original.OwnerId, State = "Completed", Draft = "新消息" };
        await turns.InsertOneAsync(future);
        var snapshot = (await viewer.Client.GetFromJsonAsync<JsonObject>(shareUrl))!;
        Assert.Equal("有 42 位观众", Assert.Single(snapshot["turns"]!.AsArray())!["draft"]!.ToString());
        using var outsider = await site.Admin.Client.GetAsync(download);
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
        await users.UpdateOneAsync(u => u.Id == account.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE])));
        using var denied = await viewer.Client.GetAsync(download);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty((await viewer.Client.GetFromJsonAsync<JsonObject>("/api/agent/shares"))!["items"]!.AsArray());
        await users.UpdateOneAsync(u => u.Id == account.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, permissions));

        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        using var hidden = await viewer.Client.GetAsync(download);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Empty((await viewer.Client.GetFromJsonAsync<JsonObject>("/api/agent/shares"))!["items"]!.AsArray());
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, false));

        var forkBody = new { revision = version, clientId = "copy-once" };
        var fork = await Json(viewer, HttpMethod.Post, shareUrl + "/fork", forkBody);
        var again = await Json(viewer, HttpMethod.Post, shareUrl + "/fork", forkBody);
        Assert.Equal(fork["id"]!.ToString(), again["id"]!.ToString());
        var forkUrl = "/api/agent/conversations/" + fork["id"];
        await Ok(site.Admin, HttpMethod.Put, grant, new { throughTurnId = future.Id });
        var refreshed = (await viewer.Client.GetFromJsonAsync<JsonObject>(shareUrl))!;
        Assert.NotEqual(version, refreshed["revision"]!.ToString());
        Assert.Equal(2, refreshed["turns"]!.AsArray().Count);
        await Ok(site.Admin, HttpMethod.Delete, grant);
        using var revoked = await viewer.Client.GetAsync(download);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        await Ok(site.Admin, HttpMethod.Delete, url);
        var copied = (await viewer.Client.GetFromJsonAsync<JsonObject>(forkUrl))!;
        Assert.Equal("有 42 位观众", Assert.Single(copied["turns"]!.AsArray())!["draft"]!.ToString());
        Assert.Null(copied["conversation"]!["parentId"]);
        Assert.Equal(1, copied["turns"]![0]!["guidanceActivityCounts"]![0]!.GetValue<int>());
        var copiedFiles = copied["artifacts"]!.AsArray();
        var copiedFile = copiedFiles.Single(f => f!["name"]!.ToString() == file.Name)!;
        Assert.Equal("uid,count\n42,1", await viewer.Client.GetStringAsync(forkUrl + "/artifacts/" + copiedFile["id"]));
        var copiedHtml = copiedFiles.Single(f => f!["name"]!.ToString() == html.Name)!;
        using var forkedHtml = await viewer.Client.GetAsync(forkUrl + "/artifacts/" + copiedHtml["id"]);
        Assert.Equal("attachment", forkedHtml.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(report, await forkedHtml.Content.ReadAsStringAsync());
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var model = builder.Build();
        var rounds = 0;
        model.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
        {
            var request = (await ctx.Request.ReadFromJsonAsync<JsonObject>())!;
            var history = request["messages"]!.ToJsonString();
            Assert.DoesNotContain("private-tool", history);
            if (Interlocked.Increment(ref rounds) == 1)
            {
                Assert.Contains("shared/" + html.Sha256, history);
                return Results.Json(new { choices = new[] { new { finish_reason = "tool_calls", message = new { role = "assistant",
                    tool_calls = new[] { new { id = "read-import", type = "function", function = new { name = "read_file",
                        arguments = JsonSerializer.Serialize(new { path = "shared/" + html.Sha256 + ".html" }) } } } } } } });
            }
            Assert.Contains("Audience total: 42", history);
            return Results.Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = "副本可读" } } } });
        });
        await model.StartAsync();
        await Ok(site.Admin, HttpMethod.Put, "/api/settings/agent", new AiSettings { Enabled = true, Provider = "Custom",
            Model = "shared-data", ApiKey = "local-test", BaseUrl = model.Urls.Single() + "/v1" });
        var follow = await Json(viewer, HttpMethod.Post, forkUrl + "/turns", new { clientId = "next", question = "读取这份 HTML 报告。" });
        var worker = await Json(site.Admin, HttpMethod.Post, "/api/transcoding/workers", new { name = "receiver-worker", kind = "Agent" });
        using var api = new HttpClient { BaseAddress = new Uri(site.Address, "/api/agent-worker/") };
        api.DefaultRequestHeaders.Add("X-Worker-Id", worker["worker"]!["id"]!.ToString());
        api.DefaultRequestHeaders.Add("X-Worker-Secret", worker["secret"]!.ToString());
        using var poll = await api.PostAsync("poll", null);
        var assignment = (await poll.Content.ReadFromJsonAsync<JsonObject>())!;
        var jobId = assignment["jobId"]!.ToString();
        Assert.Equal(follow["id"]!.ToString(), jobId);
        using var job = new HttpClient { BaseAddress = new Uri(api.BaseAddress, "jobs/" + jobId + "/") };
        foreach (var header in api.DefaultRequestHeaders)
        {
            job.DefaultRequestHeaders.Add(header.Key, header.Value);
        }
        job.DefaultRequestHeaders.Add("X-Worker-Attempt", assignment["attempt"]!.ToString());
        job.DefaultRequestHeaders.Add("X-Worker-Lease", assignment["lease"]!.ToString());
        await AgentJobRunner.RunAsync(job, assignment, Path.Combine(site.DirectoryPath, "receiver-workspace"), CancellationToken.None);
        var answered = await turns.Find(t => t.Id == jobId).SingleAsync();
        Assert.True(answered.State == "Completed", answered.Error);
        Assert.Equal("副本可读", answered.Draft);
        Assert.Equal(2, rounds);
    }

    [MongoHttpFact]
    public async Task SnapshotIncludesLegacyClarificationsAndOnlyTheChosenPrefix()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var recipient = await site.CreateUserAsync("prefix@example.test");
        await site.Context.Collection<UserAccount>("users").UpdateOneAsync(u => u.Id == recipient.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE])));
        using var viewer = site.NewBrowser();
        await viewer.LoginAsync(recipient.Email, HttpServerFixture.USER_PASSWORD);
        var chat = await Json(site.Admin, HttpMethod.Post, "/api/agent/conversations", new { });
        var id = chat["id"]!.ToString();
        var chats = site.Context.Collection<AgentConversation>("agent_conversations");
        var owner = (await chats.Find(c => c.Id == id).SingleAsync()).OwnerId;
        await chats.UpdateOneAsync(c => c.Id == id, Builders<AgentConversation>.Update.Set(c => c.RequiredPermissions, [PermissionIds.VIEW_ANALYTICS]));
        var date = DateTime.UtcNow;
        var first = new AgentTurn { Id = "a", ConversationId = id, OwnerId = owner, State = "Completed", ScopeTracked = true,
            CreatedAtUtc = date, Draft = "答案", LegacyJson = """{"replies":[{"question":"分析 [[room:1]]？","reply":"是的"}],"displayNames":{"[[room:1]]":"月光"},"activities":[{"outputJson":"private-receipt"}]}""" };
        var later = new AgentTurn { Id = "b", ConversationId = id, OwnerId = owner, State = "Completed", ScopeTracked = true,
            CreatedAtUtc = date, Draft = "另一份分析", RequiredPermissions = [PermissionIds.VIEW_ANALYTICS] };
        await site.Context.Collection<AgentTurn>("agent_turns").InsertManyAsync([first, later]);
        var grant = $"/api/agent/conversations/{id}/shares/{recipient.Id}";
        await Ok(site.Admin, HttpMethod.Put, grant, new { throughTurnId = first.Id });
        using var denied = await site.Admin.SendAsync(HttpMethod.Put, grant, new { throughTurnId = later.Id });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var inbox = await viewer.Client.GetFromJsonAsync<JsonObject>("/api/agent/shares");
        var link = Assert.Single(inbox!["items"]!.AsArray())!["id"];
        var page = (await viewer.Client.GetFromJsonAsync<JsonObject>("/api/agent/shares/" + link))!;
        var saved = Assert.Single(page["turns"]!.AsArray())!;
        Assert.Equal("分析 月光？\n\n答案", saved["draft"]!.ToString());
        Assert.Equal("是的", Assert.Single(saved["guidance"]!.AsArray())!.ToString());
        Assert.DoesNotContain("private-receipt", saved.ToJsonString());
    }

    [MongoHttpFact]
    public async Task ManualTitleWinsWhileCompletionRecordsItsOwnUsage()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var chat = await Json(site.Admin, HttpMethod.Post, "/api/agent/conversations", new { title = "首问" });
        var id = chat["id"]!.ToString();
        var conversations = site.Context.Collection<AgentConversation>("agent_conversations");
        var owner = (await conversations.Find(c => c.Id == id).SingleAsync()).OwnerId;
        var turn = new AgentTurn { ConversationId = id, OwnerId = owner, Kind = "chat", State = "Running",
            LeaseHash = Digest("lease"), LeaseUntilUtc = DateTime.UtcNow.AddMinutes(1), Attempt = 1 };
        await site.Context.Collection<AgentTurn>("agent_turns").InsertOneAsync(turn);
        await conversations.UpdateOneAsync(c => c.Id == id, Builders<AgentConversation>.Update.Set(c => c.WorkerId, "worker"));
        var store = site.App.Services.GetRequiredService<AgentConversationStore>();
        await store.ProgressAsync("worker", turn.Id, 1, "lease", new JsonObject { ["state"] = "Completed", ["draft"] = "答案" }, default);
        await Ok(site.Admin, HttpMethod.Put, "/api/agent/conversations/" + id + "/title", new { title = "手动标题" });
        await store.FinishTitleAsync("worker", turn.Id, "lease", "自动标题", 16, 4, default);
        var saved = await conversations.Find(c => c.Id == id).SingleAsync();
        Assert.Equal("手动标题", saved.Title);
        Assert.Equal("Manual", saved.TitleState);
        Assert.Equal(16, saved.TitlePromptTokens);
        Assert.Equal(4, saved.TitleCompletionTokens);
    }

    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task<JsonObject> Json(HttpBrowser browser, HttpMethod method, string path, object? body = null)
    {
        using var response = await browser.SendAsync(method, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task Ok(HttpBrowser browser, HttpMethod method, string path, object? body = null)
    {
        using var response = await browser.SendAsync(method, path, body);
        response.EnsureSuccessStatusCode();
    }
}
