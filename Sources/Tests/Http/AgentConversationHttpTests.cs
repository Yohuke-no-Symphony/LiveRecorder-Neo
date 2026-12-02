using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Agent;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentConversationHttpTests
{
    [MongoHttpFact]
    public async Task ConcurrentCreationRetriesReturnOneConversationAndPreserveItsTitle()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        const string ROUTE = "/api/agent/conversations";
        var body = new { clientId = "first-question", title = "最初的标题" };
        var chats = await Task.WhenAll(PostAsync(site.Admin, ROUTE, body), PostAsync(site.Admin, ROUTE, body));
        var id = chats[0]["id"]!.ToString();
        Assert.Equal(id, chats[1]["id"]!.ToString());
        var retry = await PostAsync(site.Admin, ROUTE, new { body.clientId, title = "重试的标题" });
        Assert.Equal(body.title, retry["title"]!.ToString());
        Assert.Equal(id, retry["id"]!.ToString());
        var history = await site.Admin.Client.GetFromJsonAsync<JsonObject>(ROUTE);
        Assert.Single(history!["items"]!.AsArray());
        var independent = await PostAsync(site.Admin, ROUTE, new { clientId = "another-question", body.title });
        Assert.NotEqual(id, independent["id"]!.ToString());
    }

    [MongoHttpFact]
    public async Task StreamsToolCallsResumesApprovalAndForksPersistedFiles()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var provider = builder.Build();
        var requests = 0;
        provider.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
        {
            var request = await ctx.Request.ReadFromJsonAsync<JsonObject>();
            if (request!["tools"] is null)
            {
                await ctx.Response.WriteAsJsonAsync(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = "直播数据核验" } } },
                    usage = new { prompt_tokens = 41, completion_tokens = 6 } });
                return;
            }
            Assert.NotEmpty(request["tools"]!.AsArray());
            Assert.Equal(requests >= 3 ? "test" : "function-model", request["model"]!.ToString());
            var round = Interlocked.Increment(ref requests);
            if (round == 2)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new
                {
                    error = new
                    {
                        code = "context_length_exceeded"
                    }
                });
                return;
            }
            if (round > 3)
            {
                await ctx.Response.WriteAsJsonAsync(new
                {
                    choices = new[] { new { finish_reason = "stop", message = new
                {
                    role = "assistant", content = new[] { new { type = "text", text = "已读取分支文件。" } }
                } } }
                });
                return;
            }
            ctx.Response.ContentType = "text/event-stream";
            async Task Frame(object delta, string? finish = null)
            {
                var data = JsonSerializer.Serialize(new
                {
                    choices = new[] { new { delta, finish_reason = finish } }
                });
                await ctx.Response.WriteAsync($"data: {data}\n\n");
            }
            if (round == 1)
            {
                var names = new[] { "list_sessions", "write_file", "publish_file", "create_report" };
                var args = new[] { "{}", """{"path":"example.csv","text":"uid,count\n42,10"}""",
                    """{"path":"example.csv"}""", """{"roomIds":["123"],"startDate":"2026-01-01","endDate":"2026-01-01"}""" };
                for (var index = 0; index < names.Length; index++)
                {
                    await Frame(new
                    {
                        tool_calls = new[] { new { index, id = $"call{index}", type = "function", function = new { name = names[index], arguments = args[index][..1] } } }
                    });
                    await Frame(new
                    {
                        tool_calls = new[] { new { index, function = new { arguments = args[index][1..] } } }
                    });
                }
                await Frame(new
                {
                }, "tool_calls");
            }
            else
            {
                await Frame(new
                {
                    content = "已生成"
                });
                await Frame(new
                {
                    content = "示例。"
                }, "stop");
            }
            await ctx.Response.WriteAsync("data: [DONE]\n\n");
        });
        await provider.StartAsync();
        using var configured = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true,
            Provider = "Custom",
            Model = "test",
            AvailableModels = ["function-model"],
            ApiKey = "test-key",
            BaseUrl = provider.Urls.Single() + "/v1"
        });
        configured.EnsureSuccessStatusCode();
        const string root = "/api/agent/conversations";
        var conversation = await PostAsync(site.Admin, root, new
        {
        });
        var id = conversation["id"]!.ToString();
        var url = $"{root}/{id}";
        var models = await site.Admin.Client.GetFromJsonAsync<JsonObject>("/api/agent/models");
        Assert.Equal(new[] { "test", "function-model" }, models!["models"]!.AsArray().Select(item => item!.ToString()));
        using var invalidModel = await site.Admin.SendAsync(HttpMethod.Post, url + "/turns", new
        {
            clientId = "q0",
            question = "提问",
            model = "unknown"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidModel.StatusCode);
        var question = new
        {
            clientId = "q1",
            question = "生成示例",
            model = "function-model"
        };
        var turn = await PostAsync(site.Admin, url + "/turns", question);
        var turnId = turn["id"]!.ToString();
        Assert.Equal(turnId, (await PostAsync(site.Admin, url + "/turns", question))["id"]!.ToString());

        var registration = await PostAsync(site.Admin, "/api/transcoding/workers", new
        {
            name = "agent",
            kind = "Agent"
        });
        using var worker = new HttpClient { BaseAddress = new Uri(site.Address, "/api/agent-worker/") };
        worker.DefaultRequestHeaders.Add("X-Agent-Execution-Version", "2");
        worker.DefaultRequestHeaders.Add("X-Worker-Id", registration["worker"]!["id"]!.ToString());
        worker.DefaultRequestHeaders.Add("X-Worker-Secret", registration["secret"]!.ToString());
        var dir = Path.Combine(site.DirectoryPath, "custom workspace", id);
        async Task Run(string? path = null)
        {
            using var poll = await worker.PostAsync("poll", null);
            poll.EnsureSuccessStatusCode();
            var assignment = (await poll.Content.ReadFromJsonAsync<JsonObject>())!;
            path ??= Path.Combine(Path.GetDirectoryName(dir)!, assignment["workspaceId"]!.ToString());
            var claimedId = assignment["jobId"]!.ToString();
            using var job = new HttpClient { BaseAddress = new Uri(worker.BaseAddress, $"jobs/{claimedId}/") };
            foreach (var header in worker.DefaultRequestHeaders)
            {
                job.DefaultRequestHeaders.Add(header.Key, header.Value);
            }
            job.DefaultRequestHeaders.Add("X-Worker-Attempt", assignment["attempt"]!.ToString());
            job.DefaultRequestHeaders.Add("X-Worker-Lease", assignment["lease"]!.ToString());
            await AgentJobRunner.RunAsync(job, assignment, path, CancellationToken.None);
        }
        await Run(dir);
        var page = (await site.Admin.Client.GetFromJsonAsync<JsonObject>(url))!;
        var suspended = Assert.Single(page["turns"]!.AsArray())!;
        Assert.Equal("AwaitingApproval", suspended["state"]!.ToString());
        Assert.Equal(1, requests);
        var approval = suspended["activities"]!.AsArray().Single(a => a!["state"]!.ToString() == "AwaitingApproval")!;
        var file = Assert.Single(page["artifacts"]!.AsArray())!;
        var download = await site.Admin.Client.GetStringAsync($"{url}/artifacts/{file["id"]}");
        Assert.Equal("uid,count\n42,10", download);
        await PostAsync(site.Admin, $"{url}/turns/{turnId}/approvals/{approval["id"]}", new
        {
            approved = false
        });
        await Run(dir);
        page = (await site.Admin.Client.GetFromJsonAsync<JsonObject>(url))!;
        var completed = Assert.Single(page["turns"]!.AsArray())!;
        Assert.Equal("Completed", completed["state"]!.ToString());
        Assert.Equal("已生成示例。", completed["draft"]!.ToString());
        Assert.True(completed["compactionCount"]!.GetValue<int>() > 0);
        Assert.Equal(3, requests);
        Assert.Equal("直播数据核验", page["conversation"]!["title"]!.ToString());
        var titledId = page["conversation"]!["id"]!.ToString();
        var titled = await site.Context.Collection<AgentConversation>("agent_conversations").Find(c => c.Id == titledId).SingleAsync();
        Assert.Equal(41, titled.TitlePromptTokens);
        Assert.Equal(6, titled.TitleCompletionTokens);
        Assert.True(File.Exists(Path.Combine(dir, "files", "cache", turnId, "1-0.json")));
        Assert.Equal(0, await site.Context.Collection<AiAnalysisJob>("ai_analysis_jobs").CountDocumentsAsync(FilterDefinition<AiAnalysisJob>.Empty));
        var branch = await PostAsync(site.Admin, url + "/fork", new
        {
            mode = "fork",
            turnId,
            clientId = "f1"
        });
        var branchId = branch["id"]!.ToString();
        var sub = (await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{root}/{branchId}"))!;
        var inherited = sub["turns"]![0]!["id"]!.ToString();
        var nested = await PostAsync(site.Admin, $"{root}/{branchId}/fork", new
        {
            mode = "fork",
            turnId = inherited,
            clientId = "f2"
        });
        var nestedId = nested["id"]!.ToString();
        await PostAsync(site.Admin, $"{root}/{nestedId}/turns", new
        {
            clientId = "q2",
            question = "接着分析"
        });
        using var removed = await site.Admin.SendAsync(HttpMethod.Delete, url);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var newDir = Path.Combine(Path.GetDirectoryName(dir)!, nestedId);
        await Run(newDir);
        Assert.Equal(download, await File.ReadAllTextAsync(Path.Combine(newDir, "files", "example.csv")));
        var latest = (await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{root}/{nestedId}"))!;
        var last = latest["turns"]!.AsArray().Last()!;
        Assert.Equal("Completed", last["state"]!.ToString());
        Assert.Equal("已读取分支文件。", last["draft"]!.ToString());
        var list = (await site.Admin.Client.GetFromJsonAsync<JsonObject>(root))!;
        Assert.Equal(2, list["items"]!.AsArray().Count);
        using var anonymous = site.NewBrowser();
        using var denied = await anonymous.Client.GetAsync($"{root}/{nestedId}");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        foreach (var child in new[] { branchId, nestedId })
        {
            using var deletion = await site.Admin.SendAsync(HttpMethod.Delete, $"{root}/{child}");
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        }
        for (var i = 0; i < 3; i++)
        {
            await Run();
        }
        Assert.False(Directory.Exists(dir));
        Assert.False(Directory.Exists(newDir));
        using var idle = await worker.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.NoContent, idle.StatusCode);
    }

    [MongoHttpFact]
    public async Task EnforcesConversationOwnershipAndRevokesStoppedLeases()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var configured = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true,
            Provider = "Custom",
            Model = "test",
            ApiKey = "fixture",
            BaseUrl = "http://127.0.0.1:1/v1"
        });
        configured.EnsureSuccessStatusCode();
        var otherUser = await site.CreateUserAsync("other-agent@example.test");
        await site.Context.Collection<UserAccount>("users").UpdateOneAsync(u => u.Id == otherUser.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE])));
        using var other = site.NewBrowser();
        await other.LoginAsync(otherUser.Email!, HttpServerFixture.USER_PASSWORD);
        const string root = "/api/agent/conversations";
        var conversation = await PostAsync(site.Admin, root, new
        {
        });
        var url = $"{root}/{conversation["id"]}";
        using var invisible = await other.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, invisible.StatusCode);
        using var cannotDelete = await other.SendAsync(HttpMethod.Delete, url);
        Assert.Equal(HttpStatusCode.NotFound, cannotDelete.StatusCode);
        var list = (await other.Client.GetFromJsonAsync<JsonObject>(root))!;
        Assert.Empty(list["items"]!.AsArray());
        var restricted = await PostAsync(other, root, new { title = "只对原权限可见" });
        var restrictedId = restricted["id"]!.ToString();
        await site.Context.Collection<AgentConversation>("agent_conversations").UpdateOneAsync(c => c.Id == restrictedId,
            Builders<AgentConversation>.Update.Set(c => c.RequiredPermissions, [PermissionIds.VIEW_OPERATIONS_ANALYTICS]));
        var masked = (await other.Client.GetFromJsonAsync<JsonObject>(root))!["items"]![0]!;
        Assert.True(masked["accessRestricted"]!.GetValue<bool>());
        Assert.Equal("", masked["title"]!.ToString());
        using var forget = await other.SendAsync(HttpMethod.Delete, $"{root}/{restrictedId}");
        Assert.Equal(HttpStatusCode.NoContent, forget.StatusCode);
        var turn = await PostAsync(site.Admin, url + "/turns", new
        {
            clientId = "first",
            question = "对比直播间"
        });
        var turnUrl = $"{url}/turns/{turn["id"]}";
        async Task<HttpClient> Register(string kind)
        {
            var registration = await PostAsync(site.Admin, "/api/transcoding/workers", new
            {
                name = Guid.NewGuid().ToString("N"),
                kind
            });
            var client = new HttpClient { BaseAddress = new Uri(site.Address, "/api/agent-worker/") };
            client.DefaultRequestHeaders.Add("X-Agent-Execution-Version", "2");
            client.DefaultRequestHeaders.Add("X-Worker-Id", registration["worker"]!["id"]!.ToString());
            client.DefaultRequestHeaders.Add("X-Worker-Secret", registration["secret"]!.ToString());
            return client;
        }
        using var analytics = await Register("Analytics");
        using var wrongKind = await analytics.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKind.StatusCode);
        using var agent = await Register("Agent");
        using var spare = await Register("Agent");
        using var poll = await agent.PostAsync("poll", null);
        var first = (await poll.Content.ReadFromJsonAsync<JsonObject>())!;
        var job = $"jobs/{turn["id"]}/";
        async Task<HttpResponseMessage> Update(JsonObject lease, object body, string operation = "progress")
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, job + operation) { Content = JsonContent.Create(body) };
            req.Headers.Add("X-Worker-Attempt", lease["attempt"]!.ToString());
            req.Headers.Add("X-Worker-Lease", lease["lease"]!.ToString());
            return await agent.SendAsync(req);
        }
        var localTool = new { name = "list_files", arguments = new { }, result = new { } };
        using var firstTool = await Update(first, localTool, "tools/first");
        firstTool.EnsureSuccessStatusCode();
        await PostAsync(site.Admin, turnUrl + "/steer", new
        {
            text = "只看昨天"
        });
        using var secondTool = await Update(first, localTool, "tools/second");
        secondTool.EnsureSuccessStatusCode();
        var guided = (await site.Admin.Client.GetFromJsonAsync<JsonObject>(url))!["turns"]![0]!;
        Assert.Equal(2, guided["activities"]!.AsArray().Count);
        Assert.Equal(0, Assert.Single(guided["guidanceOffsets"]!.AsArray())!.GetValue<int>());
        Assert.Equal(1, Assert.Single(guided["guidanceActivityCounts"]!.AsArray())!.GetValue<int>());
        using var staleGuidance = await Update(first, new
        {
            state = "Completed",
            draft = "第一段",
            guidanceCount = 0
        });
        Assert.Equal("Running", (await staleGuidance.Content.ReadFromJsonAsync<JsonObject>())!["state"]!.ToString());
        await PostAsync(site.Admin, turnUrl + "/stop", new
        {
        });
        await PostAsync(site.Admin, turnUrl + "/continue", new
        {
        });
        using var noClaim = await spare.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.NoContent, noClaim.StatusCode);
        using var resumed = await agent.PostAsync("poll", null);
        var second = (await resumed.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.NotEqual(first["lease"]!.ToString(), second["lease"]!.ToString());
        using var staleLease = await Update(first, new
        {
            state = "Completed",
            draft = "旧节点"
        });
        Assert.Equal(HttpStatusCode.Conflict, staleLease.StatusCode);
        using var done = await Update(second, new
        {
            state = "Completed",
            draft = "第一段。续写",
            guidanceCount = 1
        });
        done.EnsureSuccessStatusCode();
        var rerun = await PostAsync(site.Admin, url + "/fork", new
        {
            mode = "redo",
            clientId = "redo",
            turnId = turn["id"]!.ToString()
        });
        var edited = await PostAsync(site.Admin, url + "/fork", new
        {
            mode = "edit",
            clientId = "edit",
            turnId = turn["id"]!.ToString(),
            question = "改为今天"
        });
        var repeated = await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{root}/{rerun["id"]}");
        var changed = await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{root}/{edited["id"]}");
        Assert.Equal("对比直播间", repeated!["turns"]![0]!["question"]!.ToString());
        Assert.Equal("改为今天", changed!["turns"]![0]!["question"]!.ToString());
    }

    private static async Task<JsonObject> PostAsync(HttpBrowser browser, string route, object body)
    {
        using var result = await browser.SendAsync(HttpMethod.Post, route, body);
        Assert.True(result.IsSuccessStatusCode, $"{result.StatusCode}: {await result.Content.ReadAsStringAsync()}");
        return (await result.Content.ReadFromJsonAsync<JsonObject>())!;
    }
}
