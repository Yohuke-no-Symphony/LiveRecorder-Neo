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
    public async Task JoinedSnapshotCanBeSharedAndContinuedAfterOriginalIsRevoked()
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
        var senderPresets = await Json(site.Admin, HttpMethod.Post, "/api/agent/presets", new { name = "sender-preset-name", text = "sender-private-prompt" });
        var senderPresetId = senderPresets["items"]![0]!["id"]!.ToString();
        var receiverPresets = await Json(viewer, HttpMethod.Post, "/api/agent/presets", new { name = "接收者", text = "recipient-private-prompt" });
        var recipientPresetId = receiverPresets["items"]![0]!["id"]!.ToString();
        await Ok(viewer, HttpMethod.Put, "/api/agent/presets/selection", new { presetId = recipientPresetId });
        var chat = await Json(site.Admin, HttpMethod.Post, "/api/agent/conversations", new { title = "归档", presetId = senderPresetId });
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
            LegacyJson = "raw-private-transcript", State = "Completed", SystemPromptSnapshot = "sender-private-prompt", PromptPresetId = senderPresetId,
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
        var link = await PublishAsync(site.Admin, url, turn.Id, "first");
        var shareUrl = CardPath(link);
        var page = (await viewer.Client.GetFromJsonAsync<JsonObject>(shareUrl))!;
        Assert.True(page["canJoin"]!.GetValue<bool>());
        Assert.Empty((await Json(viewer, HttpMethod.Get, "/api/agent/conversations"))["items"]!.AsArray());
        Assert.Equal(1, page["turns"]![0]!["guidanceActivityCounts"]![0]!.GetValue<int>());
        Assert.DoesNotContain("private-tool", page.ToJsonString());
        Assert.DoesNotContain("raw-private-transcript", page.ToJsonString());
        Assert.DoesNotContain("sender-private-prompt", page.ToJsonString());
        Assert.DoesNotContain("sender-preset-name", page.ToJsonString());
        Assert.DoesNotContain(senderPresetId, page.ToJsonString());
        var download = shareUrl + "/artifacts/" + html.Id;
        using var sharedHtml = await viewer.Client.GetAsync(download);
        Assert.Equal("attachment", sharedHtml.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(report, await sharedHtml.Content.ReadAsStringAsync());

        await turns.UpdateOneAsync(t => t.Id == turn.Id, Builders<AgentTurn>.Update.Set(t => t.Draft, "原会话已更新"));
        var future = new AgentTurn { ConversationId = id, OwnerId = original.OwnerId, CreatedAtUtc = turn.CreatedAtUtc.AddSeconds(1), State = "Completed", Draft = "新消息" };
        await turns.InsertOneAsync(future);
        var snapshot = (await viewer.Client.GetFromJsonAsync<JsonObject>(shareUrl))!;
        Assert.Equal("有 42 位观众", Assert.Single(snapshot["turns"]!.AsArray())!["draft"]!.ToString());
        var joined = await Task.WhenAll(Json(viewer, HttpMethod.Post, shareUrl + "/join"), Json(viewer, HttpMethod.Post, shareUrl + "/join"));
        var fork = joined[0];
        Assert.Equal(fork["id"]!.ToString(), joined[1]["id"]!.ToString());
        var joinedHistory = await Json(viewer, HttpMethod.Get, "/api/agent/conversations");
        Assert.Equal(fork["id"]!.ToString(), Assert.Single(joinedHistory["items"]!.AsArray())!["id"]!.ToString());
        var forkUrl = "/api/agent/conversations/" + fork["id"];
        await Ok(site.Admin, HttpMethod.Delete, url + "/share-links/" + link["id"]);
        await AssertStatusAsync(viewer, HttpMethod.Get, download, HttpStatusCode.NotFound);
        await AssertStatusAsync(viewer, HttpMethod.Post, shareUrl + "/join", HttpStatusCode.NotFound);
        await Ok(site.Admin, HttpMethod.Delete, url);
        var copied = (await viewer.Client.GetFromJsonAsync<JsonObject>(forkUrl))!;
        Assert.Equal("有 42 位观众", Assert.Single(copied["turns"]!.AsArray())!["draft"]!.ToString());
        Assert.Null(copied["conversation"]!["parentId"]);
        Assert.Equal(recipientPresetId, copied["conversation"]!["presetId"]!.ToString());
        var copy = await turns.Find(t => t.ConversationId == fork["id"]!.ToString() && t.SharedCopy).SingleAsync();
        Assert.Null(copy.SystemPromptSnapshot);
        Assert.Null(copy.PromptPresetId);
        Assert.Equal(1, copied["turns"]![0]!["guidanceActivityCounts"]![0]!.GetValue<int>());
        var copiedFiles = copied["artifacts"]!.AsArray();
        var copiedFile = copiedFiles.Single(f => f!["name"]!.ToString() == file.Name)!;
        Assert.Equal("uid,count\n42,1", await viewer.Client.GetStringAsync(forkUrl + "/artifacts/" + copiedFile["id"]));
        var copiedHtml = copiedFiles.Single(f => f!["name"]!.ToString() == html.Name)!;
        using var forkedHtml = await viewer.Client.GetAsync(forkUrl + "/artifacts/" + copiedHtml["id"]);
        Assert.Equal("attachment", forkedHtml.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(report, await forkedHtml.Content.ReadAsStringAsync());
        var reshared = await PublishAsync(viewer, forkUrl, copied["turns"]![0]!["id"]!.ToString(), "from-my-records");
        var resharedPage = await Json(site.Admin, HttpMethod.Get, CardPath(reshared));
        Assert.Equal("有 42 位观众", Assert.Single(resharedPage["turns"]!.AsArray())!["draft"]!.ToString());
        await users.UpdateOneAsync(u => u.Id == account.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, new([PermissionIds.AGENT_USE])));
        await AssertStatusAsync(viewer, HttpMethod.Get, forkUrl, HttpStatusCode.Forbidden);
        await users.UpdateOneAsync(u => u.Id == account.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, permissions));
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var model = builder.Build();
        var rounds = 0;
        model.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
        {
            var request = (await ctx.Request.ReadFromJsonAsync<JsonObject>())!;
            var history = request["messages"]!.ToJsonString();
            Assert.DoesNotContain("private-tool", history);
            Assert.DoesNotContain("sender-private-prompt", history);
            Assert.Equal(AgentSystemPrompt.DEFAULT + "\n\nrecipient-private-prompt", request["messages"]![0]!["content"]!.ToString());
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
        api.DefaultRequestHeaders.Add("X-Agent-Execution-Version", "2");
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
        var first = new AgentTurn { Id = "a", ConversationId = id, OwnerId = owner, Question = "第一问", State = "Completed", ScopeTracked = true,
            CreatedAtUtc = date, Draft = "答案", LegacyJson = """{"replies":[{"question":"分析 [[room:1]]？","reply":"是的"}],"displayNames":{"[[room:1]]":"月光"},"activities":[{"outputJson":"private-receipt"}]}""" };
        var later = new AgentTurn { Id = "b", ConversationId = id, OwnerId = owner, Question = "第二问", State = "Running", ScopeTracked = true,
            CreatedAtUtc = date, Draft = "另一份分析", RequiredPermissions = [PermissionIds.VIEW_ANALYTICS] };
        var turns = site.Context.Collection<AgentTurn>("agent_turns");
        await turns.InsertManyAsync([first, later]);
        var url = $"/api/agent/conversations/{id}";
        Assert.Empty((await site.Admin.Client.GetFromJsonAsync<JsonArray>(url + "/share-links"))!);
        var firstRequest = new { throughTurnId = first.Id, clientId = "publish-first" };
        var earliest = await Json(site.Admin, HttpMethod.Post, url + "/share-links", firstRequest);
        var retried = await PublishAsync(site.Admin, url, first.Id, "publish-first");
        Assert.Equal(earliest["id"]!.ToString(), retried["id"]!.ToString());
        Assert.Equal(earliest["token"]!.ToString(), retried["token"]!.ToString());
        using var inProgress = await site.Admin.SendAsync(HttpMethod.Post, url + "/share-links",
            new { throughTurnId = later.Id, clientId = "publish-both", allowUnprivilegedView = true });
        Assert.Equal(HttpStatusCode.Conflict, inProgress.StatusCode);
        await turns.UpdateOneAsync(t => t.Id == later.Id, Builders<AgentTurn>.Update.Set(t => t.State, "Completed"));
        var expanded = await PublishAsync(site.Admin, url, later.Id, "publish-both", true);
        Assert.NotEqual(earliest["token"]!.ToString(), expanded["token"]!.ToString());
        var links = await site.Admin.Client.GetFromJsonAsync<JsonArray>(url + "/share-links");
        Assert.Equal(2, links!.Count);
        var firstLink = Assert.Single(links, row => row!["id"]!.ToString() == earliest["id"]!.ToString())!;
        Assert.Equal(first.Id, firstLink["throughTurnId"]!.ToString());
        Assert.Equal(first.Question, firstLink["throughQuestion"]!.ToString());
        Assert.False(firstLink["allowUnprivilegedView"]!.GetValue<bool>());
        var secondLink = Assert.Single(links, row => row!["id"]!.ToString() == expanded["id"]!.ToString())!;
        Assert.Equal(later.Id, secondLink["throughTurnId"]!.ToString());
        Assert.True(secondLink["allowUnprivilegedView"]!.GetValue<bool>());
        var page = await Json(viewer, HttpMethod.Get, CardPath(earliest));
        Assert.True(page["canJoin"]!.GetValue<bool>());
        var saved = Assert.Single(page["turns"]!.AsArray())!;
        Assert.Equal("分析 月光？\n\n答案", saved["draft"]!.ToString());
        Assert.Equal("是的", Assert.Single(saved["guidance"]!.AsArray())!.ToString());
        Assert.DoesNotContain("private-receipt", saved.ToJsonString());
        await Ok(site.Admin, HttpMethod.Delete, url + "/share-links/" + earliest["id"]);
        await AssertStatusAsync(viewer, HttpMethod.Get, CardPath(earliest), HttpStatusCode.NotFound);
        using var replay = await site.Admin.SendAsync(HttpMethod.Post, url + "/share-links", firstRequest);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        var remaining = await Json(viewer, HttpMethod.Get, CardPath(expanded));
        Assert.Equal(2, remaining["turns"]!.AsArray().Count);
        Assert.False(remaining["canJoin"]!.GetValue<bool>());
        await AssertStatusAsync(viewer, HttpMethod.Post, CardPath(expanded) + "/join", HttpStatusCode.Forbidden);
        Assert.Equal(expanded["id"]!.ToString(), Assert.Single((await site.Admin.Client.GetFromJsonAsync<JsonArray>(url + "/share-links"))!)!["id"]!.ToString());
    }

    [MongoHttpFact]
    public async Task LinkAccessChecksCurrentAccountPermissionsAndLimitsDownloadsToPublishedFiles()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var owner = await site.CreateUserAsync("link-owner@example.test");
        var reader = await site.CreateUserAsync("link-reader@example.test");
        var accounts = site.Context.Collection<UserAccount>("users");
        var full = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS]);
        await accounts.UpdateOneAsync(u => u.Id == owner.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, full));
        using var publisher = site.NewBrowser();
        await publisher.LoginAsync(owner.Email, HttpServerFixture.USER_PASSWORD);
        using var viewer = site.NewBrowser();
        await viewer.LoginAsync(reader.Email, HttpServerFixture.USER_PASSWORD);
        using var anonymous = site.NewBrowser();

        var conversation = await Json(publisher, HttpMethod.Post, "/api/agent/conversations", new { title = "运营分析" });
        var id = conversation["id"]!.ToString();
        var conversationUrl = "/api/agent/conversations/" + id;
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        var source = new BroadcastSession { ProjectionReady = true };
        await sessions.InsertOneAsync(source);
        var publishedTurn = new AgentTurn
        {
            ConversationId = id, OwnerId = owner.Id, State = "Completed", Question = "哪天观众更多？", ScopeTracked = true,
            RequiredPermissions = [PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS], SourceSessionIds = [source.Id]
        };
        var later = new AgentTurn
        {
            ConversationId = id, OwnerId = owner.Id, State = "Completed", ScopeTracked = true, CreatedAtUtc = publishedTurn.CreatedAtUtc.AddSeconds(1)
        };
        await site.Context.Collection<AgentTurn>("agent_turns").InsertManyAsync([publishedTurn, later]);
        const string csv = "date,total\n2026-12-01,42";
        var file = new AgentArtifact
        {
            ConversationId = id, OwnerId = owner.Id, TurnId = publishedTurn.Id, Name = "观众.csv", ContentType = "text/csv",
            Size = Encoding.UTF8.GetByteCount(csv), Sha256 = Digest(csv)
        };
        var laterFile = new AgentArtifact
        {
            ConversationId = id, OwnerId = owner.Id, TurnId = later.Id, Name = "later.csv", ContentType = "text/csv", Size = file.Size, Sha256 = file.Sha256
        };
        await site.Context.Collection<AgentArtifact>("agent_artifacts").InsertManyAsync([file, laterFile]);
        var directory = Path.Combine(site.DataDirectory, "agent", "files", Digest(owner.Id));
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, file.Sha256), csv);

        var restrictedLink = await PublishAsync(publisher, conversationUrl, publishedTurn.Id, "restricted");
        var openLink = await PublishAsync(publisher, conversationUrl, publishedTurn.Id, "open", true);
        var restrictedCard = CardPath(restrictedLink);
        var openCard = CardPath(openLink);
        var attachment = "/artifacts/" + file.Id + "?download=1";
        await AssertShareDeniedAsync(anonymous, openCard, attachment, HttpStatusCode.Unauthorized);
        foreach (var partial in new[] { PermissionSet.Empty, new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS]) })
        {
            await accounts.UpdateOneAsync(u => u.Id == reader.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, partial));
            await AssertShareDeniedAsync(viewer, restrictedCard, attachment, HttpStatusCode.Forbidden);
            var page = await Json(viewer, HttpMethod.Get, openCard);
            Assert.False(page["canJoin"]!.GetValue<bool>());
            Assert.Equal(publishedTurn.Question, Assert.Single(page["turns"]!.AsArray())!["question"]!.ToString());
            Assert.Equal(file.Id, Assert.Single(page["files"]!.AsArray())!["id"]!.ToString());
            using var download = await viewer.Client.GetAsync(openCard + attachment);
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(csv, await download.Content.ReadAsStringAsync());
            await AssertStatusAsync(viewer, HttpMethod.Get, openCard + "/artifacts/" + laterFile.Id, HttpStatusCode.NotFound);
            await AssertStatusAsync(viewer, HttpMethod.Post, openCard + "/join", HttpStatusCode.Forbidden);
        }
        await accounts.UpdateOneAsync(u => u.Id == reader.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, full));
        Assert.Empty((await Json(viewer, HttpMethod.Get, "/api/agent/conversations"))["items"]!.AsArray());
        Assert.True((await Json(viewer, HttpMethod.Get, restrictedCard))["canJoin"]!.GetValue<bool>());
        Assert.True((await Json(viewer, HttpMethod.Get, openCard))["canJoin"]!.GetValue<bool>());
        await AssertStatusAsync(viewer, HttpMethod.Get, restrictedCard + attachment, HttpStatusCode.OK);
        await AssertStatusAsync(viewer, HttpMethod.Delete, conversationUrl + "/share-links/" + openLink["id"], HttpStatusCode.NotFound);

        await accounts.UpdateOneAsync(u => u.Id == owner.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, new([PermissionIds.AGENT_USE])));
        await AssertShareDeniedAsync(viewer, openCard, attachment, HttpStatusCode.Forbidden);
        await accounts.UpdateOneAsync(u => u.Id == owner.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, full));
        await sessions.UpdateOneAsync(s => s.Id == source.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        await AssertShareDeniedAsync(viewer, openCard, attachment, HttpStatusCode.NotFound);
        await sessions.UpdateOneAsync(s => s.Id == source.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, false));
        await accounts.UpdateOneAsync(u => u.Id == reader.Id, Builders<UserAccount>.Update.Set(u => u.Status, "Disabled"));
        await AssertShareDeniedAsync(viewer, openCard, attachment, HttpStatusCode.Unauthorized);
        await Ok(publisher, HttpMethod.Delete, conversationUrl);
        await AssertStatusAsync(publisher, HttpMethod.Get, openCard, HttpStatusCode.NotFound);
        await AssertStatusAsync(publisher, HttpMethod.Get, restrictedCard + attachment, HttpStatusCode.NotFound);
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

    private static Task<JsonObject> PublishAsync(HttpBrowser browser, string conversationUrl, string turnId, string clientId, bool allowUnprivilegedView = false) =>
        Json(browser, HttpMethod.Post, conversationUrl + "/share-links", new { throughTurnId = turnId, clientId, allowUnprivilegedView });

    private static string CardPath(JsonObject link) => "/api/agent/share-links/" + link["token"]!.GetValue<string>();

    private static async Task AssertShareDeniedAsync(HttpBrowser browser, string cardPath, string attachment, HttpStatusCode expected)
    {
        await AssertStatusAsync(browser, HttpMethod.Get, cardPath, expected);
        await AssertStatusAsync(browser, HttpMethod.Get, cardPath + attachment, expected);
        await AssertStatusAsync(browser, HttpMethod.Post, cardPath + "/join", expected);
    }

    private static async Task AssertStatusAsync(HttpBrowser browser, HttpMethod method, string path, HttpStatusCode expected)
    {
        using var response = await browser.SendAsync(method, path);
        Assert.Equal(expected, response.StatusCode);
    }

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
