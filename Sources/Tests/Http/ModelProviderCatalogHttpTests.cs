using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Yohuke.LiveRecorder.Application;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class ModelProviderCatalogHttpTests
{
    [MongoHttpFact]
    public async Task SavesBothRuntimesAtomicallyAndLeasesTheOriginallySelectedCredential()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var remote = builder.Build();
        var discoveries = 0;
        remote.MapGet("/v1/models", (HttpContext http) =>
        {
            Assert.Equal("Bearer key-b", http.Request.Headers.Authorization.ToString());
            Interlocked.Increment(ref discoveries);
            return new { data = new[] { new { id = "shared" }, new { id = "another" }, new { id = "shared" } } };
        });
        remote.MapGet("/rejected/models", () => Results.Text("secret provider debug payload", statusCode: 401));
        remote.MapPost("/v1/chat/completions", () => Results.Text("secret provider debug payload", statusCode: 403));
        await remote.StartAsync();

        const string configuration = "/api/settings/ai-configuration";
        var original = (await site.Admin.Client.GetFromJsonAsync<AiConfigurationRequest>(configuration))!;
        var a = new AiProviderInstance
        {
            Id = "a", Name = "Analytics", Preset = "Custom", BaseUrl = "https://example.test/v1", ApiKey = "key-a",
            DefaultModel = "shared", Models = [new() { Id = "shared", ReasoningEfforts = ["Default", "High"] }]
        };
        var b = a with { Id = "b", Name = "Agent", BaseUrl = remote.Urls.Single() + "/v1", ApiKey = "key-b",
            Models = [new() { Id = "shared", ReasoningEfforts = ["Low", "Medium"] }] };
        var draft = new AiConfigurationRequest(original.Catalog with
        {
            Providers = [a, b], AnalyticsProviderId = a.Id, AnalyticsModel = "shared", AnalyticsReasoningEffort = "High",
            AgentProviderIds = [b.Id], AgentDefaultProviderId = b.Id, AgentDefaultReasoningEffort = "Medium"
        }, new() { Enabled = true, MaxModelRequests = 9 }, new() { Enabled = true, MaxModelRequests = 3 });
        using var initial = await site.Admin.SendAsync(HttpMethod.Put, configuration, draft);
        initial.EnsureSuccessStatusCode();
        var saved = (await initial.Content.ReadFromJsonAsync<AiConfigurationRequest>())!;
        Assert.All(saved.Catalog.Providers, p => { Assert.True(p.HasApiKey); Assert.Empty(p.ApiKey); });
        Assert.DoesNotContain("key-b", await File.ReadAllTextAsync(site.ConfigFile));
        Assert.Equal((9, 3), (saved.Analytics.MaxModelRequests, saved.Agent.MaxModelRequests));
        using var stale = await site.Admin.SendAsync(HttpMethod.Put, configuration, draft);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var savedB = saved.Catalog.Providers.Single(p => p.Id == "b");
        const string discovery = "/api/settings/model-providers/models";
        using var list = await site.Admin.SendAsync(HttpMethod.Post, discovery, savedB);
        list.EnsureSuccessStatusCode();
        Assert.Equal(new[] { "another", "shared" }, (await list.Content.ReadFromJsonAsync<JsonObject>())!["models"]!.AsArray().Select(v => v!.ToString()));
        using var redirectKey = await site.Admin.SendAsync(HttpMethod.Post, discovery, savedB with { BaseUrl = a.BaseUrl });
        Assert.Equal(HttpStatusCode.BadRequest, redirectKey.StatusCode);
        Assert.Equal(1, discoveries);
        using var rejected = await site.Admin.SendAsync(HttpMethod.Post, discovery, savedB with
        {
            ApiKey = "key-b", BaseUrl = remote.Urls.Single() + "/rejected"
        });
        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        var diagnosis = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("401", diagnosis);
        Assert.DoesNotContain("secret provider debug payload", diagnosis);

        var models = (await site.Admin.Client.GetFromJsonAsync<JsonObject>("/api/agent/models"))!;
        Assert.Equal("shared", models["defaultModel"]!.ToString());
        Assert.Equal("b", Assert.Single(models["providers"]!.AsArray())!["id"]!.ToString());
        Assert.DoesNotContain("baseUrl", models.ToJsonString());
        const string chats = "/api/agent/conversations";
        var conversation = await PostAsync(site.Admin, chats, new { });
        var send = $"{chats}/{conversation["id"]}/turns";
        using var forbidden = await site.Admin.SendAsync(HttpMethod.Post, send, new { clientId = "x", question = "检查", providerId = "a" });
        Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        using var wrongEffort = await site.Admin.SendAsync(HttpMethod.Post, send, new { clientId = "x", question = "检查", reasoningEffort = "High" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongEffort.StatusCode);
        var turn = await PostAsync(site.Admin, send, new { clientId = "once", question = "按原配置", providerId = "b", model = "shared", reasoningEffort = "Low" });
        Assert.Equal("Low", turn["reasoningEffort"]!.ToString());
        Assert.Null(turn["modelSnapshot"]);
        using var changed = await site.Admin.SendAsync(HttpMethod.Put, configuration, saved with { Catalog = saved.Catalog with
        {
            Providers = [saved.Catalog.Providers[0], savedB with { BaseUrl = "https://changed.example.test/v1", ApiKey = "rotated" }]
        } });
        changed.EnsureSuccessStatusCode();
        var node = await PostAsync(site.Admin, "/api/transcoding/workers", new { name = "test-agent", kind = "Agent" });
        using var worker = new HttpClient { BaseAddress = new Uri(site.Address, "/api/agent-worker/") };
        worker.DefaultRequestHeaders.Add("X-Agent-Execution-Version", "2");
        worker.DefaultRequestHeaders.Add("X-Worker-Id", node["worker"]!["id"]!.ToString());
        worker.DefaultRequestHeaders.Add("X-Worker-Secret", node["secret"]!.ToString());
        using var poll = await worker.PostAsync("poll", null);
        poll.EnsureSuccessStatusCode();
        var assignment = (await poll.Content.ReadFromJsonAsync<JsonObject>())!;
        worker.DefaultRequestHeaders.Add("X-Worker-Attempt", assignment["attempt"]!.ToString());
        worker.DefaultRequestHeaders.Add("X-Worker-Lease", assignment["lease"]!.ToString());
        var input = (await worker.GetFromJsonAsync<JsonObject>($"jobs/{assignment["jobId"]}/input"))!;
        Assert.Equal("key-b", input["apiKey"]!.ToString());
        Assert.Equal(b.BaseUrl, input["settings"]!["baseUrl"]!.ToString());
        Assert.Equal("Low", input["settings"]!["reasoningEffort"]!.ToString());
        using var job = new HttpClient { BaseAddress = new Uri(worker.BaseAddress, $"jobs/{assignment["jobId"]}/") };
        foreach (var header in worker.DefaultRequestHeaders)
        {
            job.DefaultRequestHeaders.Add(header.Key, header.Value);
        }
        await AgentJobRunner.RunAsync(job, assignment, Path.Combine(site.DirectoryPath, "work", conversation["id"]!.ToString()), CancellationToken.None);
        var page = (await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{chats}/{conversation["id"]}"))!;
        Assert.Equal("AI_HTTP_403", Assert.Single(page["turns"]!.AsArray())!["error"]!.ToString());
        Assert.DoesNotContain("secret provider debug payload", page.ToJsonString());
        var fork = $"{chats}/{conversation["id"]}/fork";
        var redo = new { mode = "redo", clientId = "retry", turnId = turn["id"]!.ToString(), providerId = "b", model = "shared", reasoningEffort = "High" };
        using var invalidFork = await site.Admin.SendAsync(HttpMethod.Post, fork, redo);
        Assert.Equal(HttpStatusCode.BadRequest, invalidFork.StatusCode);
        var validFork = await PostAsync(site.Admin, fork, redo with { reasoningEffort = "Medium" });
        Assert.NotEqual(conversation["id"]!.ToString(), validFork["id"]!.ToString());
    }

    [MongoHttpFact]
    public async Task MigratesIndependentLegacyConnectionsAndReasoningOptionsWithoutReencryptingKeys()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var configured = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "DeepSeek", Model = "deepseek-v4-pro", ApiKey = "old-secret", BaseUrl = "https://api.deepseek.com"
        });
        configured.EnsureSuccessStatusCode();
        var persisted = JsonNode.Parse(await File.ReadAllTextAsync(site.ConfigFile))!.AsObject();
        persisted.Remove("modelProviders");
        var cipher = site.App.Services.GetRequiredService<ISecretProtector>().Protect("old-secret");
        persisted["agent"] = JsonSerializer.SerializeToNode(new AiSettings
        {
            Enabled = true, Provider = "DeepSeek", Model = "deepseek-v4-pro", ApiKey = cipher, BaseUrl = "https://api.deepseek.com"
        }, JsonFiles.Options);
        Assert.NotEqual("old-secret", cipher);
        await File.WriteAllTextAsync(site.ConfigFile, persisted.ToJsonString(JsonFiles.Options));
        await site.Context.Collection<BsonDocument>("schema_migrations").UpdateOneAsync(new BsonDocument("_id", "server"),
            Builders<BsonDocument>.Update.Set("Version", "0.3"));
        await site.Context.Collection<AgentTurn>("agent_turns").InsertOneAsync(new AgentTurn { Id = "old-queued", Model = "deepseek-v4-pro", State = "Queued" });
        await site.RestartAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var migrated = (await site.Admin.Client.GetFromJsonAsync<AiConfigurationRequest>("/api/settings/ai-configuration"))!;
        var agent = migrated.Catalog.Providers.Single(p => p.Id == migrated.Catalog.AgentDefaultProviderId);
        Assert.Equal(new[] { "Default", "None", "Low", "High", "Max" }, agent.Models.Single().ReasoningEfforts);
        Assert.Empty(agent.ApiKey);
        var turn = await site.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == "old-queued").SingleAsync();
        Assert.Equal((agent.Id, cipher), (turn.ProviderId, turn.ModelSnapshot!.ApiKey));
    }

    [MongoHttpFact]
    public async Task ReusesEqualConnectionsWithDifferentCiphertextsAndKeepsTheMigratedCatalogOnReplay()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var protector = site.App.Services.GetRequiredService<ISecretProtector>();
        var persisted = JsonNode.Parse(await File.ReadAllTextAsync(site.ConfigFile))!.AsObject();
        persisted.Remove("modelProviders");
        var legacy = new AiSettings { Provider = "OpenAI", Model = "o3", Enabled = true, ApiKey = protector.Protect("same-key") };
        persisted["ai"] = JsonSerializer.SerializeToNode(legacy, JsonFiles.Options);
        legacy.ApiKey = protector.Protect("same-key");
        legacy.MaxToolCalls = 7;
        persisted["agent"] = JsonSerializer.SerializeToNode(legacy, JsonFiles.Options);
        Assert.NotEqual(persisted["ai"]!["apiKey"]!.ToString(), legacy.ApiKey);
        await File.WriteAllTextAsync(site.ConfigFile, persisted.ToJsonString(JsonFiles.Options));
        var schema = site.Context.Collection<BsonDocument>("schema_migrations");
        for (var pass = 0; pass < 2; pass++)
        {
            await schema.UpdateOneAsync(new BsonDocument("_id", "server"), Builders<BsonDocument>.Update.Set("Version", "0.3"));
            await site.RestartAsync();
            await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
            var config = (await site.Admin.Client.GetFromJsonAsync<AiConfigurationRequest>("/api/settings/ai-configuration"))!;
            var shared = Assert.Single(config.Catalog.Providers);
            Assert.Equal((shared.Id, shared.Id, 0, 7), (config.Catalog.AnalyticsProviderId, config.Catalog.AgentDefaultProviderId,
                config.Analytics.MaxToolCalls, config.Agent.MaxToolCalls));
            var disk = JsonNode.Parse(await File.ReadAllTextAsync(site.ConfigFile))!;
            Assert.Null(disk["ai"]!["apiKey"]);
            Assert.Null(disk["agent"]!["baseUrl"]);
            Assert.Contains("Medium", shared.Models.Single().ReasoningEfforts);
        }
    }

    private static async Task<JsonObject> PostAsync(HttpBrowser browser, string path, object body)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }
}
