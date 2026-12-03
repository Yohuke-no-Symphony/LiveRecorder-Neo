using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentPromptHttpTests
{
    private const string GLOBAL = "/api/settings/agent-prompt";
    private const string PRESETS = "/api/agent/presets";
    private const string CHATS = "/api/agent/conversations";

    [MongoHttpFact]
    public async Task RemembersPrivateChoicesAndFreezesEveryEnqueuedTurnAcrossChangesAndResume()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var admin = site.Admin;
        var builtIn = await ReadAsync(admin, HttpMethod.Get, GLOBAL);
        Assert.Equal(AgentSystemPrompt.DEFAULT, builtIn["text"]!.ToString());
        Assert.Equal(AgentSystemPrompt.DEFAULT, builtIn["defaultText"]!.ToString());
        Assert.Equal(AgentSystemPrompt.DEFAULT, JsonNode.Parse(await File.ReadAllTextAsync(site.ConfigFile))!["agentSystemPrompt"]!.ToString());
        const string global = "  # 全局\r\n保留换行  ";
        const string supplement = "\n  私有约定 A  ";
        await StatusAsync(admin, HttpMethod.Put, GLOBAL, new { text = "  " }, HttpStatusCode.BadRequest);
        var saved = await ReadAsync(admin, HttpMethod.Put, GLOBAL, new { text = global });
        Assert.Equal(global, saved["text"]!.ToString());
        await ReadAsync(admin, HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", Model = "prompt-test", ApiKey = "test", BaseUrl = "http://127.0.0.1:1/v1"
        });
        var other = await site.CreateUserAsync("prompt-owner@example.test");
        await site.Context.Collection<UserAccount>("users").UpdateOneAsync(x => x.Id == other.Id,
            Builders<UserAccount>.Update.Set(x => x.Permissions, new PermissionSet([PermissionIds.AGENT_USE])));
        using var user = site.NewBrowser();
        await user.LoginAsync(other.Email, HttpServerFixture.USER_PASSWORD);
        await StatusAsync(user, HttpMethod.Get, GLOBAL, null, HttpStatusCode.Forbidden);
        var created = await ReadAsync(user, HttpMethod.Post, PRESETS, new { name = "  选项一  ", text = supplement });
        var preset = Assert.Single(created["items"]!.AsArray())!;
        var id = preset["id"]!.ToString();
        Assert.Equal("选项一", preset["name"]!.ToString());
        Assert.Equal(supplement, preset["text"]!.ToString());
        Assert.Empty((await ReadAsync(admin, HttpMethod.Get, PRESETS))["items"]!.AsArray());
        var selection = new { presetId = id };
        var onlyGlobal = new JsonObject { ["presetId"] = null };
        await StatusAsync(admin, HttpMethod.Post, CHATS, selection, HttpStatusCode.NotFound);
        await StatusAsync(admin, HttpMethod.Put, PRESETS + "/" + id, new { name = "外部", text = "覆盖" }, HttpStatusCode.NotFound);
        await StatusAsync(admin, HttpMethod.Delete, PRESETS + "/" + id, null, HttpStatusCode.NotFound);
        await StatusAsync(admin, HttpMethod.Put, PRESETS + "/selection", selection, HttpStatusCode.NotFound);
        var otherChat = (await ReadAsync(admin, HttpMethod.Post, CHATS, new { }))["id"]!.ToString();
        await StatusAsync(admin, HttpMethod.Post, $"{CHATS}/{otherChat}/turns", new { clientId = "foreign", question = "问题", presetId = id }, HttpStatusCode.NotFound);

        Assert.Equal(id, (await ReadAsync(user, HttpMethod.Put, PRESETS + "/selection", selection))["lastPresetId"]!.ToString());
        var chat = await ReadAsync(user, HttpMethod.Post, CHATS, new { clientId = "new-chat" });
        Assert.Equal(id, chat["presetId"]!.ToString());
        var url = CHATS + "/" + chat["id"];
        await ReadAsync(user, HttpMethod.Put, PRESETS + "/selection", onlyGlobal);
        Assert.Null((await ReadAsync(user, HttpMethod.Post, CHATS, new { }))["presetId"]);
        Assert.Equal(id, (await ReadAsync(user, HttpMethod.Post, CHATS, new { clientId = "new-chat" }))["presetId"]!.ToString());
        var turn = await ReadAsync(user, HttpMethod.Post, url + "/turns", new { clientId = "once", question = "问题" });
        var turnId = turn["id"]!.ToString();
        Assert.False(turn.ContainsKey("systemPromptSnapshot"));
        await StatusAsync(user, HttpMethod.Post, url + "/turns", new JsonObject { ["clientId"] = "once", ["question"] = "问题", ["presetId"] = null }, HttpStatusCode.Conflict);
        var reset = await ReadAsync(admin, HttpMethod.Post, GLOBAL + "/reset");
        Assert.Equal(AgentSystemPrompt.DEFAULT, reset["text"]!.ToString());
        const string edited = "编辑后的私有正文";
        await ReadAsync(user, HttpMethod.Put, PRESETS + "/" + id, new { name = "编辑", text = edited });
        var turns = site.Context.Collection<AgentTurn>("agent_turns");
        var worker = await ReadAsync(admin, HttpMethod.Post, "/api/transcoding/workers", new { name = "prompt-runner", kind = "Agent" });
        using var api = new HttpClient { BaseAddress = new Uri(site.Address, "/api/agent-worker/") };
        api.DefaultRequestHeaders.Add("X-Worker-Id", worker["worker"]!["id"]!.ToString());
        api.DefaultRequestHeaders.Add("X-Worker-Secret", worker["secret"]!.ToString());
        using var legacyPoll = await api.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.NoContent, legacyPoll.StatusCode);
        api.DefaultRequestHeaders.Add(AgentExecutionProtocol.VERSION_HEADER, "1");
        using var versionOne = await api.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.NoContent, versionOne.StatusCode);
        api.DefaultRequestHeaders.Remove(AgentExecutionProtocol.VERSION_HEADER);
        api.DefaultRequestHeaders.Add(AgentExecutionProtocol.VERSION_HEADER, "2");
        async Task AssertLeasedOriginalAsync()
        {
            using var poll = await api.PostAsync("poll", null);
            var claim = (await poll.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal(turnId, claim["jobId"]!.ToString());
            api.DefaultRequestHeaders.Remove("X-Worker-Attempt");
            api.DefaultRequestHeaders.Remove("X-Worker-Lease");
            api.DefaultRequestHeaders.Add("X-Worker-Attempt", claim["attempt"]!.ToString());
            api.DefaultRequestHeaders.Add("X-Worker-Lease", claim["lease"]!.ToString());
            var path = $"jobs/{turnId}/input";
            var input = (await api.GetFromJsonAsync<JsonObject>(path))!;
            Assert.Equal(global + "\n\n" + supplement, input["systemPrompt"]!.ToString());
            api.DefaultRequestHeaders.Remove(AgentExecutionProtocol.VERSION_HEADER);
            using var downgraded = await api.GetAsync(path);
            Assert.Equal(HttpStatusCode.Conflict, downgraded.StatusCode);
            api.DefaultRequestHeaders.Add(AgentExecutionProtocol.VERSION_HEADER, "2");
        }
        await AssertLeasedOriginalAsync();
        var control = url + "/turns/" + turnId;
        await ReadAsync(user, HttpMethod.Post, control + "/stop", new { });
        await ReadAsync(user, HttpMethod.Post, control + "/continue", new { });
        await AssertLeasedOriginalAsync();
        using var complete = await api.PostAsJsonAsync($"jobs/{turnId}/progress", new { state = "Completed", draft = "回答", guidanceCount = 0 });
        complete.EnsureSuccessStatusCode();
        var second = await ReadAsync(user, HttpMethod.Post, url + "/turns", new { clientId = "two", question = "再问" });
        var secondId = second["id"]!.ToString();
        Assert.Equal(AgentSystemPrompt.DEFAULT + "\n\n" + edited, (await turns.Find(t => t.Id == secondId).SingleAsync()).SystemPromptSnapshot);
        var branch = await ReadAsync(user, HttpMethod.Post, url + "/fork", new { mode = "redo", turnId, clientId = "redo" });
        var branchId = branch["id"]!.ToString();
        Assert.Equal(id, branch["presetId"]!.ToString());
        Assert.Equal(AgentSystemPrompt.DEFAULT + "\n\n" + edited, (await turns.Find(t => t.ConversationId == branchId).SingleAsync()).SystemPromptSnapshot);
        var cleared = await ReadAsync(user, HttpMethod.Put, url + "/preset", onlyGlobal);
        Assert.Null(cleared["presetId"]);
        var selected = await ReadAsync(user, HttpMethod.Put, url + "/preset", selection);
        Assert.Equal(id, selected["presetId"]!.ToString());
        Assert.Equal(id, (await ReadAsync(user, HttpMethod.Get, PRESETS))["lastPresetId"]!.ToString());
        var empty = await ReadAsync(user, HttpMethod.Delete, PRESETS + "/" + id);
        Assert.Empty(empty["items"]!.AsArray());
        Assert.Null(empty["lastPresetId"]);
        var afterDelete = await ReadAsync(user, HttpMethod.Get, url);
        Assert.Null(afterDelete["conversation"]!["presetId"]);
        Assert.Null((await ReadAsync(user, HttpMethod.Get, CHATS + "/" + branchId))["conversation"]!["presetId"]);
        var globalTurn = await ReadAsync(user, HttpMethod.Post, url + "/turns", new { clientId = "global", question = "下一问" });
        var globalId = globalTurn["id"]!.ToString();
        Assert.Equal(AgentSystemPrompt.DEFAULT, (await turns.Find(t => t.Id == globalId).SingleAsync()).SystemPromptSnapshot);
        Assert.Equal(global + "\n\n" + supplement, (await turns.Find(t => t.Id == turnId).SingleAsync()).SystemPromptSnapshot);
        api.DefaultRequestHeaders.Remove(AgentExecutionProtocol.VERSION_HEADER);
        using var noDefaultLease = await api.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.NoContent, noDefaultLease.StatusCode);
        var legacy = new AgentTurn { ConversationId = otherChat, OwnerId = (await site.Context.Collection<AgentConversation>("agent_conversations").Find(c => c.Id == otherChat).SingleAsync()).OwnerId };
        await turns.InsertOneAsync(legacy);
        using var oldWork = await api.PostAsync("poll", null);
        Assert.Equal(legacy.Id, (await oldWork.Content.ReadFromJsonAsync<JsonObject>())!["jobId"]!.ToString());
    }

    [MongoHttpFact]
    public async Task NewPresetCopiesTheCurrentFullGlobalTextAndKeepsItsOwnEditableVersion()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var viewer = await site.CreateUserAsync("template@example.test");
        var users = site.Context.Collection<UserAccount>("users");
        await users.UpdateOneAsync(u => u.Id == viewer.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([])));
        using var user = site.NewBrowser();
        await StatusAsync(user, HttpMethod.Get, PRESETS + "/template", null, HttpStatusCode.Unauthorized);
        await user.LoginAsync(viewer.Email, HttpServerFixture.USER_PASSWORD);
        await StatusAsync(user, HttpMethod.Get, PRESETS + "/template", null, HttpStatusCode.Forbidden);
        await users.UpdateOneAsync(u => u.Id == viewer.Id, Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE])));
        var full = " 全局\r\n" + new string('A', AgentSystemPrompt.MAX_LENGTH - 5);
        Assert.Equal(AgentSystemPrompt.MAX_LENGTH, full.Length);
        await ReadAsync(site.Admin, HttpMethod.Put, GLOBAL, new { text = full });
        var template = await ReadAsync(user, HttpMethod.Get, PRESETS + "/template");
        Assert.Single(template);
        Assert.Equal(full, template["text"]!.ToString());
        var catalog = await ReadAsync(user, HttpMethod.Post, PRESETS, new { name = "自己的版本", text = template["text"]!.ToString() });
        var id = catalog["items"]![0]!["id"]!.ToString();
        Assert.Equal(full, catalog["items"]![0]!["text"]!.ToString());
        await ReadAsync(site.Admin, HttpMethod.Put, GLOBAL, new { text = "新版" });
        Assert.Equal("新版", (await ReadAsync(user, HttpMethod.Get, PRESETS + "/template"))["text"]!.ToString());
        Assert.Equal(full, (await ReadAsync(user, HttpMethod.Get, PRESETS))["items"]![0]!["text"]!.ToString());
        await ReadAsync(user, HttpMethod.Put, PRESETS + "/" + id, new { name = "自己的版本", text = "个人修改" });
        Assert.Equal("新版", (await ReadAsync(site.Admin, HttpMethod.Get, GLOBAL))["text"]!.ToString());
    }

    [MongoHttpFact]
    public async Task MigrationOnlyInitializesMissingOrBlankTextAndKeepsCustomTextOnReplay()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var schema = site.Context.Collection<BsonDocument>("schema_migrations");
        foreach (var candidate in new string?[] { null, "  \r\n", " \r\n# Custom\r\n保留原样  " })
        {
            var config = JsonNode.Parse(await File.ReadAllTextAsync(site.ConfigFile))!.AsObject();
            if (candidate is null)
            {
                config.Remove("agentSystemPrompt");
            }
            else
            {
                config["agentSystemPrompt"] = candidate;
            }
            await File.WriteAllTextAsync(site.ConfigFile, config.ToJsonString());
            await schema.UpdateOneAsync(new BsonDocument("_id", "server"), Builders<BsonDocument>.Update.Set("Version", "0.4"));
            await site.RestartAsync();
            var actual = JsonNode.Parse(await File.ReadAllTextAsync(site.ConfigFile))!["agentSystemPrompt"]!.ToString();
            Assert.Equal(string.IsNullOrWhiteSpace(candidate) ? AgentSystemPrompt.DEFAULT : candidate, actual);
            schema = site.Context.Collection<BsonDocument>("schema_migrations");
            Assert.Equal("0.8", (await schema.Find(new BsonDocument("_id", "server")).SingleAsync())["Version"].AsString);
        }
    }

    private static async Task<JsonObject> ReadAsync(HttpBrowser client, HttpMethod method, string path, object? body = null)
    {
        using var response = await client.SendAsync(method, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task StatusAsync(HttpBrowser client, HttpMethod method, string path, object? body, HttpStatusCode status)
    {
        using var response = await client.SendAsync(method, path, body);
        Assert.Equal(status, response.StatusCode);
    }
}
