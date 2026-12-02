using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Agent;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentPlaybackCitationTests
{
    private const string PLAYBACK = "/sessions/recording-1?at=71260&event=87&revision=1";
    private const string ORIGIN = "https://live.bilibili.com";
    private const string ROOM_LINK = "[直播间](https://live.bilibili.com/42)";
    private const string PREVIOUS_PLAYBACK = "/sessions/recording-2?at=2040000";

    [Fact]
    public void PreservesPublishedPrefixesAndMatchesTheExactReceiptAfterJournalRecovery()
    {
        const string start = "/sessions/recording-1?at=0";
        var previous = $"已有[外站资料](https://another.test{PLAYBACK})。";
        var issued = new JsonObject();
        var playback = new AgentPlaybackCitations(issued);
        playback.Record("create_playback_link", new JsonObject { ["url"] = start }, previous.Length);
        playback.Record("read_evidence", new JsonObject { ["url"] = PLAYBACK }, previous.Length);
        var recovered = new AgentPlaybackCitations(JsonNode.Parse(issued.ToJsonString())!.AsObject());
        var other = "[外部资料](https://another.test/sessions/another?at=0)";
        var draft = previous + $"[开头](//recorder.test{start}) [弹幕](<{ORIGIN}{WebUtility.HtmlEncode(PLAYBACK)}>) " + other;
        var expected = previous + $"[开头]({start}) [弹幕](<{PLAYBACK}>) " + other;
        for (var length = previous.Length; length <= draft.Length; length++)
        {
            Assert.StartsWith(recovered.Markdown(draft[..length]), expected);
        }
        Assert.Equal(expected, recovered.Markdown(draft, complete: true));
    }

    [MongoHttpFact]
    public async Task SuppliesOnlyOwnedCompletedPlaybackReceiptsToAFollowUp()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var settings = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://agent.test/v1", Model = "test", ApiKey = "test"
        });
        settings.EnsureSuccessStatusCode();
        using var created = await site.Admin.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { });
        var id = (await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<string>();
        var chat = await site.Context.Collection<AgentConversation>("agent_conversations").Find(c => c.Id == id).SingleAsync();
        AgentActivity Receipt(string name, string url, string state = "Completed") => new()
        {
            Name = name, State = state, Output = JsonSerializer.Serialize(new { url })
        };
        var prior = new AgentTurn
        {
            ConversationId = id, OwnerId = chat.OwnerId, State = "Completed",
            Activities = [Receipt("read_evidence", PLAYBACK), Receipt("create_playback_link", PREVIOUS_PLAYBACK),
                Receipt("read_file", "/sessions/other?at=1"), Receipt("read_evidence", "/sessions/failed?at=1", "Failed")]
        };
        var shared = new AgentTurn
        {
            ConversationId = id, OwnerId = chat.OwnerId, State = "Completed", SharedCopy = true,
            Activities = [Receipt("read_evidence", "/sessions/shared?at=1")]
        };
        await site.Context.Collection<AgentTurn>("agent_turns").InsertManyAsync([prior, shared]);
        using var sent = await site.Admin.SendAsync(HttpMethod.Post, $"/api/agent/conversations/{id}/turns", new { clientId = "followup", question = "再给我回放" });
        sent.EnsureSuccessStatusCode();
        var store = site.App.Services.GetRequiredService<AgentConversationStore>();
        const int VERSION = AgentExecutionProtocol.FROZEN_PROMPTS_VERSION;
        var lease = JsonSerializer.SerializeToNode(await store.PollAsync("worker", VERSION, default), JsonFiles.Options)!;
        var input = await store.InputAsync("worker", lease["jobId"]!.ToString(), lease["attempt"]!.GetValue<int>(), lease["lease"]!.ToString(), VERSION, default);
        var urls = JsonSerializer.SerializeToNode(input, JsonFiles.Options)!["playbackUrls"]!.AsArray();
        Assert.Equal(new[] { PLAYBACK, PREVIOUS_PLAYBACK }, urls.Select(url => url!.GetValue<string>()).Order());
    }

    [Theory]
    [InlineData("create_playback_link")]
    [InlineData("read_evidence")]
    public async Task PublishesToolPlaybackPathsInStreamedAnswersAndHtml(string tool)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var provider = builder.Build();
        var html = $"<a href=\"{ORIGIN}{WebUtility.HtmlEncode(PLAYBACK)}\">回放</a><script>const replay = {JsonSerializer.Serialize(ORIGIN + PLAYBACK)}</script>";
        var round = 0;
        provider.MapPost("/chat/completions", async (HttpContext http) =>
        {
            switch (++round)
            {
                case 1:
                    var calls = new[]
                    {
                        Call(tool, new { evidenceId = "evidence" }),
                        Call("write_file", new { path = "report.html", text = html }),
                        Call("publish_file", new { path = "report.html" })
                    };
                    await http.Response.WriteAsJsonAsync(new { choices = new[] { new { finish_reason = "tool_calls",
                        message = new { role = "assistant", tool_calls = calls } } } });
                    break;
                case 2:
                    await http.Response.WriteAsJsonAsync(new { choices = new[] { new { finish_reason = "length",
                        message = new { role = "assistant", content = "看[回放](https://live.bili" } } } });
                    break;
                default:
                    http.Response.ContentType = "text/event-stream";
                    foreach (var piece in new[] { "bili.com" + PLAYBACK, $") [上次回放]({ORIGIN}{PREVIOUS_PLAYBACK}) " + ROOM_LINK })
                    {
                        var frame = new { choices = new[] { new { delta = new { content = piece }, finish_reason = "stop" } } };
                        await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(frame)}\n\n");
                    }
                    await http.Response.WriteAsync("data: [DONE]\n\n");
                    break;
            }
        });
        await provider.StartAsync();
        var drafts = new List<string>();
        string? publishedHtml = null;
        var input = new
        {
            question = "回放", timeZone = "Asia/Shanghai", asOfUtc = DateTime.UtcNow, history = Array.Empty<object>(), playbackUrls = new[] { PREVIOUS_PLAYBACK },
            settings = new AiSettings { Model = "mock", BaseUrl = provider.Urls.Single(), MaxModelRequests = 3 },
            tools = new[] { new { type = "function", function = new { name = tool } } }
        };
        using var api = new HttpClient(new AiWorkerTestHttpHandler(async (request, ct) =>
        {
            object reply = input;
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/progress":
                    var progress = (await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!;
                    if (progress["draft"] is JsonValue draft)
                    {
                        drafts.Add(draft.GetValue<string>());
                    }
                    reply = new { state = progress["state"]?.ToString() ?? "Running" };
                    break;
                case "/artifacts":
                    publishedHtml = await request.Content!.ReadAsStringAsync(ct);
                    reply = new { id = "published" };
                    break;
                case var path when path.StartsWith("/tools/", StringComparison.Ordinal):
                    var call = (await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!;
                    reply = call["name"]!.ToString() == tool ? (object)new { state = "Completed", value = new { url = PLAYBACK } }
                        : new { state = call.ContainsKey("result") ? "Completed" : "Running", value = call["result"] };
                    break;
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
        })) { BaseAddress = new("http://coordinator.test/") };
        var root = Directory.CreateTempSubdirectory("agent-playback-");
        try
        {
            await AgentJobRunner.RunAsync(api, new() { ["turnId"] = "turn" }, Path.Combine(root.FullName, "workspace"), default);
            var expected = $"看[回放]({PLAYBACK}) [上次回放]({PREVIOUS_PLAYBACK}) {ROOM_LINK}";
            Assert.Equal(expected, drafts[^1]);
            Assert.All(drafts, draft => Assert.StartsWith(draft, expected));
            Assert.Equal(html.Replace(ORIGIN + "/sessions/", "/sessions/", StringComparison.Ordinal), publishedHtml);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static object Call(string tool, object arguments) => new
    {
        id = tool, type = "function", function = new { name = tool, arguments = JsonSerializer.Serialize(arguments) }
    };
}
