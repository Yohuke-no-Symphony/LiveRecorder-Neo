using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Xunit;
using Yohuke.LiveRecorder.Agent;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentOutputContinuationHttpTests
{
    [Theory]
    [InlineData("json", 2, 0, "Completed", "第一段，第二段。")]
    [InlineData("stream", 2, 0, "Completed", "第一段，第二段。")]
    [InlineData("near", 2, 1, "Completed", "第一段，第二段。")]
    [InlineData("thinking", 2, 0, "Completed", "第二段。")]
    [InlineData("tools", 7, 2, "Completed", "第二段。")]
    [InlineData("replayedTools", 8, 2, "Interrupted", "")]
    [InlineData("deepseekDefault", 4, 1, "Completed", "第二段。")]
    [InlineData("deepseekJson", 4, 1, "Completed", "第二段。")]
    [InlineData("deepseekExplicit", 4, 1, "Interrupted", "")]
    [InlineData("deepseekRestricted", 4, 1, "Interrupted", "")]
    [InlineData("stalled", 4, 1, "Interrupted", "")]
    [InlineData("limited", 1, 0, "Interrupted", "第一段，")]
    public async Task ContinuesWithinTheSameTurnAndRespectsRequestLimits(string scenario, int expectedRequests, int expectedCompactions, string state, string answer)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var provider = builder.Build();
        var requests = new List<JsonObject>();
        var toolCalls = new List<string>();
        var progress = new List<JsonObject>();
        var deepSeek = scenario.StartsWith("deepseek", StringComparison.Ordinal);
        provider.MapPost("/chat/completions", async (HttpContext http) =>
        {
            var body = (await http.Request.ReadFromJsonAsync<JsonObject>())!;
            requests.Add(body);
            var round = requests.Count;
            var tools = scenario == "tools";
            var cutTools = tools && round is 2 or 3 or 5 or 6;
            var truncated = scenario switch
            {
                "tools" => cutTools,
                "replayedTools" => round % 2 == 0,
                "stalled" => true,
                _ when deepSeek => body["thinking"]?["type"]?.ToString() != "disabled",
                _ => round == 1
            };
            var completeTools = (tools && round is 1 or 4) || (scenario == "replayedTools" && !truncated) ||
                (deepSeek && !truncated && round == 3);
            var text = truncated ? scenario is "json" or "stream" or "near" or "limited" ? "第一段，" : "" : completeTools ? "" : "第二段。";
            var message = new JsonObject { ["role"] = "assistant", ["content"] = text };
            if (truncated && text.Length == 0)
            {
                message["reasoning_content"] = "private reasoning";
            }
            if (completeTools || cutTools)
            {
                var calls = new JsonArray(Call("read_metric", "one" + round, "{}", 0));
                if (tools && round != 1)
                {
                    calls.Add(Call("read_room", "two" + round, cutTools ? "{\"page\":" : "{\"page\":1}", 1));
                }
                message["tool_calls"] = calls;
            }
            var finish = truncated ? "length" : completeTools ? "tool_calls" : "stop";
            if (scenario is "stream" or "tools" or "deepseekDefault")
            {
                http.Response.ContentType = "text/event-stream";
                var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = message, ["finish_reason"] = finish }) };
                await http.Response.WriteAsync($"data: {data.ToJsonString()}\n\ndata: [DONE]\n\n");
            }
            else
            {
                await http.Response.WriteAsJsonAsync(new { choices = new[] { new { message, finish_reason = finish } } });
            }
        });
        await provider.StartAsync();
        var history = deepSeek || scenario is "stalled" or "near" ? new JsonArray(new JsonObject { ["question"] = "旧问题", ["answer"] = scenario == "near" ? new string('A', 180_000) : "旧回答",
            ["operatorUpdates"] = new JsonArray("保留口径") }) : new JsonArray();
        if (scenario == "near")
        {
            var question = new JsonObject { ["parts"] = new JsonArray(new string('q', 400), new JsonObject { ["kind"] = "user", ["uid"] = "9007199254740993" }) };
            history[0]!["question"] = question;
            history[0]!["operatorUpdates"]!.AsArray().Add(question.DeepClone());
        }
        const string frozenPrompt = "  管理员提示词\n\n 私有补充约定  ";
        var input = new
        {
            systemPrompt = frozenPrompt,
            allowNonThinkingRecovery = deepSeek && scenario != "deepseekRestricted",
            settings = new AiSettings { Model = "mock", Provider = deepSeek ? "DeepSeek" : "Custom", BaseUrl = provider.Urls.Single(),
                ReasoningEffort = scenario == "deepseekExplicit" ? "High" : "Default",
                MaxOutputTokens = 256, ContextWindowTokens = scenario == "near" ? 65_536 : 0,
                MaxModelRequests = scenario switch { "limited" => 1, "replayedTools" => 9, _ => 0 } }, apiKey = "",
            tools = new[] { "read_metric", "read_room" }.Select(n => new { type = "function", function = new { name = n,
                parameters = new { type = "object" } } }).ToArray(), question = "检查数据", asOfUtc = DateTime.UtcNow, timeZone = "Asia/Shanghai", history
        };
        using var api = new HttpClient(new AiWorkerTestHttpHandler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            object response = input;
            if (path == "/progress")
            {
                var data = (await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!;
                progress.Add(data);
                response = new { state = data["state"]?.ToString() ?? "Running", guidance = new[] { "最新口径" } };
            }
            else if (path.StartsWith("/tools/", StringComparison.Ordinal))
            {
                var data = (await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!;
                toolCalls.Add(data["name"]!.ToString());
                response = new { state = "Completed", value = new { metric = 7 } };
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
        })) { BaseAddress = new Uri("http://coordinator.test/") };
        var root = Directory.CreateTempSubdirectory("agent-output-");
        try
        {
            var assignment = new JsonObject { ["turnId"] = "turn" };
            await AgentJobRunner.RunAsync(api, assignment, Path.Combine(root.FullName, "workspace"), CancellationToken.None);
            Assert.Equal((expectedRequests, state), (requests.Count, progress.Last()["state"]!.ToString()));
            Assert.Equal(answer, progress.Last(v => v.ContainsKey("draft"))["draft"]!.ToString());
            Assert.Equal(expectedCompactions, progress.Count(p => p.ContainsKey("compactionCount")));
            Assert.All(requests, body =>
            {
                Assert.Equal(256, body["max_tokens"]!.GetValue<int>());
                Assert.Equal(frozenPrompt, body["messages"]![0]!["content"]!.ToString());
            });
            if (scenario is "stream" or "json")
            {
                Assert.Null(requests[1]["tools"]);
                Assert.Contains("第一段，", requests[1]["messages"]!.AsArray().Select(m => m!["content"]!.ToString()));
            }
            if (scenario == "near")
            {
                var first = JsonNode.Parse(requests[0]["messages"]![1]!["content"]!.ToString())!;
                var second = JsonNode.Parse(requests[1]["messages"]![1]!["content"]!.ToString())!;
                Assert.Single(first["history"]!.AsArray());
                Assert.Empty(second["history"]!.AsArray());
                Assert.Equal("保留口径", second["earlierTools"]![0]!["operatorUpdates"]![0]!.ToString());
                var parts = second["earlierTools"]![0]!["question"]!["parts"]!.AsArray();
                Assert.Equal(320, parts[0]!.GetValue<string>().Length);
                Assert.Equal("9007199254740993", parts[1]!["uid"]!.GetValue<string>());
                Assert.True(JsonNode.DeepEquals(parts, second["earlierTools"]![0]!["operatorUpdates"]![1]!["parts"]));
            }
            if (scenario == "tools")
            {
                Assert.Equal(new[] { "read_metric", "read_room" }, toolCalls);
                var prompt = JsonNode.Parse(requests[3]["messages"]![1]!["content"]!.ToString())!;
                Assert.Equal("read_metric", prompt["earlierTools"]![0]!["tool"]!.ToString());
                Assert.Equal("最新口径", prompt["operatorUpdates"]![0]!.ToString());
            }
            if (scenario is "deepseekDefault" or "deepseekJson")
            {
                Assert.All(requests.Take(2), body => Assert.Null(body["thinking"]));
                Assert.All(requests.Skip(2), body => Assert.Equal("disabled", body["thinking"]!["type"]!.ToString()));
                Assert.Equal("read_metric", Assert.Single(toolCalls));
            }
            if (scenario == "replayedTools")
            {
                Assert.Equal("read_metric", Assert.Single(toolCalls));
            }
            if (scenario == "deepseekExplicit")
            {
                Assert.All(requests, body => Assert.Equal("high", body["reasoning_effort"]!.ToString()));
            }
            if (scenario == "deepseekRestricted")
            {
                Assert.All(requests, body => Assert.Null(body["thinking"]));
            }
            if (state == "Interrupted")
            {
                Assert.Equal(scenario == "limited" ? "AI_CALL_LIMIT_REACHED" : "AI_OUTPUT_LIMIT_REACHED", progress.Last()["error"]!.ToString());
            }
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static JsonObject Call(string name, string id, string arguments, int index) => new()
    {
        ["index"] = index, ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments }
    };
}
