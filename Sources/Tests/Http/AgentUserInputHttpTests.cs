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
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证主动提问、同回合恢复和公开问答记录。</summary>
public sealed class AgentUserInputHttpTests
{
    private const string CHATS = "/api/agent/conversations";
    private const string TOOL = "request_user_input";
    private const string SELECTED = "按观众去重";
    private const string CUSTOM = "按观众和礼物类型分组";

    [MongoHttpFact]
    public async Task ResumedModelReceivesEachAnswerOnItsOriginalCallAndReplansMixedTools()
    {
        string[] questions = ["弹幕按哪种口径统计？", "礼物按哪种口径统计？", "互动按哪种口径统计？"];
        object[] submissions = [new { kind = "option", optionIndex = 1 }, new { kind = "text", text = CUSTOM }, new { kind = "skip" }];
        var requests = new List<JsonObject>();
        await using var provider = await StartModelAsync(request =>
        {
            requests.Add(request);
            return requests.Count switch
            {
                1 => Calls(Call("write_file", "premature", new { path = "premature.txt", text = "scope undecided" }),
                    Call(TOOL, "mixed-question", Question(questions[0]))),
                2 or 3 or 4 => Calls(Call(TOOL, $"ask-{requests.Count - 2}", Question(questions[requests.Count - 2]))),
                _ => Final("按已确认的口径完成统计。")
            };
        });
        await using var site = await HttpServerFixture.CreateAsync();
        await ConfigureAsync(site, provider.Urls.Single());
        using var worker = await RegisterAsync(site);
        var chat = await CreateChatAsync(site.Admin);
        var turn = await AddTurnAsync(site.Admin, chat, "生成报告");
        var workspace = Path.Combine(site.DirectoryPath, "question-workspace");

        for (var i = 0; i < questions.Length; i++)
        {
            await RunAsync(worker, turn, workspace);
            var waiting = await ReadTurnAsync(site.Admin, chat, turn);
            Assert.Equal("AwaitingUserInput", waiting["state"]!.ToString());
            Assert.Equal(i + 2, requests.Count);
            var activity = Assert.Single(waiting["activities"]!.AsArray(), a => a!["state"]!.ToString() == "AwaitingUserInput")!;
            var input = activity["userInput"]!;
            Assert.Equal(questions[i], input["question"]!.ToString());
            Assert.Equal(SELECTED, input["options"]![1]!["label"]!.ToString());
            Assert.True(input["options"]![1]!["recommended"]!.GetValue<bool>());
            var path = $"{CHATS}/{chat}/turns/{turn}/user-input/{activity["id"]}";
            var answered = await PostAsync(site.Admin, path, submissions[i]);
            Assert.Equal(turn, answered["id"]!.ToString());
            Assert.Equal("Queued", answered["state"]!.ToString());
            var retry = await PostAsync(site.Admin, path, submissions[i]);
            Assert.Equal("Queued", retry["state"]!.ToString());
        }

        await RunAsync(worker, turn, workspace);
        var completed = await ReadTurnAsync(site.Admin, chat, turn);
        Assert.Equal("Completed", completed["state"]!.ToString());
        Assert.Equal(3, completed["activities"]!.AsArray().Count);
        Assert.Equal(5, requests.Count);
        Assert.False(File.Exists(Path.Combine(workspace, "files", "premature.txt")));
        Assert.Contains(requests[0]["tools"]!.AsArray(), t => t!["function"]!["name"]!.ToString() == TOOL);
        Assert.NotNull(ToolResult(requests[1], "premature")["error"]);
        Assert.NotNull(ToolResult(requests[1], "mixed-question")["error"]);
        var selected = ToolResult(requests[2], "ask-0");
        Assert.Equal("option", selected["kind"]!.ToString());
        Assert.Equal(1, selected["optionIndex"]!.GetValue<int>());
        Assert.Equal(SELECTED, selected["text"]!.ToString());
        Assert.Equal(CUSTOM, ToolResult(requests[3], "ask-1")["text"]!.ToString());
        Assert.Equal("skip", ToolResult(requests[4], "ask-2")["kind"]!.ToString());
        await VerifySharedAnswersAsync(site, worker, chat, turn, questions);
    }

    [MongoHttpFact]
    public async Task PendingQuestionReleasesItsLeaseAndSlotButKeepsConversationOrder()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await ConfigureAsync(site);
        using var worker = await RegisterAsync(site);
        using var other = await CreateReaderAsync(site);
        var chat = await CreateChatAsync(site.Admin);
        var turn = await AddTurnAsync(site.Admin, chat, "比较观众");
        var turnPath = $"{CHATS}/{chat}/turns/{turn}";
        var assignment = await ClaimAsync(worker, turn);
        using var job = JobClient(worker, assignment);
        var invalidOptions = JsonSerializer.SerializeToNode(Question("如何统计？"))!;
        invalidOptions["options"]![0]!["recommended"] = true;
        using var ambiguous = await job.PostAsJsonAsync("tools/ambiguous", new { name = TOOL, arguments = invalidOptions });
        Assert.Equal(HttpStatusCode.BadRequest, ambiguous.StatusCode);
        using var asked = await job.PostAsJsonAsync("tools/input-call", new { name = TOOL, arguments = Question("如何统计？") });
        asked.EnsureSuccessStatusCode();
        using var revoked = await job.PostAsJsonAsync("progress", new { state = "Completed", draft = "late" });
        Assert.Equal(HttpStatusCode.Conflict, revoked.StatusCode);
        var path = turnPath + "/user-input/input-call";
        using var denied = await other.SendAsync(HttpMethod.Post, path, new { kind = "skip" });
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var invalid = await site.Admin.SendAsync(HttpMethod.Post, path, new { kind = "option", optionIndex = 20 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var steering = await site.Admin.SendAsync(HttpMethod.Post, turnPath + "/steer", new { text = "普通补充" });
        Assert.Equal(HttpStatusCode.Conflict, steering.StatusCode);

        var next = await AddTurnAsync(site.Admin, chat, "后续回合");
        await VerifyWaitingPageAsync(site, chat, turn, next);
        var separateChat = await CreateChatAsync(site.Admin);
        var independent = await AddTurnAsync(site.Admin, separateChat, "另一个会话");
        var otherAssignment = await ClaimAsync(worker, independent);
        using var otherJob = JobClient(worker, otherAssignment);
        using var finished = await otherJob.PostAsJsonAsync("progress", new { state = "Completed", draft = "done" });
        finished.EnsureSuccessStatusCode();
        using var noWork = await worker.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.NoContent, noWork.StatusCode);

        var events = $"{CHATS}/{chat}/events?watchTurnId={turn}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var feed = await site.Admin.Client.GetAsync(events, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        feed.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await feed.Content.ReadAsStreamAsync(timeout.Token));
        var current = await ReadSnapshotTurnAsync(reader, turn, timeout.Token);
        Assert.Equal("AwaitingUserInput", current["state"]!.ToString());
        var stopped = await PostAsync(site.Admin, turnPath + "/stop", new { });
        Assert.Equal("Cancelled", Assert.Single(stopped["activities"]!.AsArray())!["state"]!.ToString());
        var changed = await ReadSnapshotTurnAsync(reader, turn, timeout.Token);
        Assert.Equal("Stopped", changed["state"]!.ToString());
        using var reconnect = await site.Admin.Client.GetAsync(events, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        reconnect.EnsureSuccessStatusCode();
        using var reconnected = new StreamReader(await reconnect.Content.ReadAsStreamAsync(timeout.Token));
        var restored = await ReadSnapshotTurnAsync(reconnected, turn, timeout.Token);
        Assert.Equal("Stopped", restored["state"]!.ToString());
        using var late = await site.Admin.SendAsync(HttpMethod.Post, path, new { kind = "skip" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        await ClaimAsync(worker, next);
    }

    [MongoHttpFact]
    public async Task ConflictingAnswersNeverReplaceTheWinningAnswerEvenIfTheWorkerJournalIsLost()
    {
        var calls = 0;
        await using var provider = await StartModelAsync(_ =>
        {
            calls++;
            return Calls(Call(TOOL, "choose", Question("按哪种口径？")));
        });
        await using var site = await HttpServerFixture.CreateAsync();
        await ConfigureAsync(site, provider.Urls.Single());
        using var worker = await RegisterAsync(site);
        var chat = await CreateChatAsync(site.Admin);
        var turn = await AddTurnAsync(site.Admin, chat, "报告");
        await RunAsync(worker, turn, Path.Combine(site.DirectoryPath, "original-workspace"));
        var pending = await ReadTurnAsync(site.Admin, chat, turn);
        Assert.Equal("", pending["draft"]!.ToString());
        var activity = Assert.Single(pending["activities"]!.AsArray())!;
        var path = $"{CHATS}/{chat}/turns/{turn}/user-input/{activity["id"]}";
        var responses = await Task.WhenAll(
            site.Admin.SendAsync(HttpMethod.Post, path, new { kind = "text", text = "first" }),
            site.Admin.SendAsync(HttpMethod.Post, path, new { kind = "text", text = "second" }));
        using var first = responses[0];
        using var second = responses[1];
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var accepted = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var text = accepted == first ? "first" : "second";
        var retry = await PostAsync(site.Admin, path, new { kind = "text", text });
        Assert.Equal("Queued", retry["state"]!.ToString());

        await RunAsync(worker, turn, Path.Combine(site.DirectoryPath, "empty-workspace"));
        var interrupted = await ReadTurnAsync(site.Admin, chat, turn);
        Assert.Equal("Interrupted", interrupted["state"]!.ToString());
        Assert.Contains("journal", interrupted["error"]!.ToString(), StringComparison.OrdinalIgnoreCase);
        var stored = Assert.Single(interrupted["activities"]!.AsArray())!;
        Assert.Equal("Completed", stored["state"]!.ToString());
        Assert.Equal(text, stored["userInput"]!["answer"]!["text"]!.ToString());
        Assert.Equal(1, calls);
    }

    private static async Task VerifyWaitingPageAsync(HttpServerFixture site, string chat, string waitingId, string nextId)
    {
        var turns = site.Context.Collection<AgentTurn>("agent_turns");
        var next = await turns.Find(t => t.Id == nextId).SingleAsync();
        var queued = Enumerable.Range(1, 45).Select(index => new AgentTurn
        {
            ConversationId = chat, OwnerId = next.OwnerId, Question = $"排队任务 {index}", CreatedAtUtc = next.CreatedAtUtc.AddSeconds(index)
        }).ToArray();
        await turns.InsertManyAsync(queued);
        var first = (await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{CHATS}/{chat}"))!;
        var latest = first["turns"]!.AsArray();
        var waiting = Assert.Single(latest, t => t!["id"]!.ToString() == waitingId)!;
        Assert.Equal("AwaitingUserInput", waiting["state"]!.ToString());
        var anchor = first["nextBefore"]!.ToString();
        Assert.Equal(latest.First(t => t!["id"]!.ToString() != waitingId)!["id"]!.ToString(), anchor);
        var older = (await site.Admin.Client.GetFromJsonAsync<JsonObject>($"{CHATS}/{chat}?before={anchor}"))!;
        Assert.Null(older["nextBefore"]);
        var ids = latest.Concat(older["turns"]!.AsArray()).Select(t => t!["id"]!.ToString()).ToHashSet();
        Assert.True(ids.SetEquals(queued.Select(t => t.Id).Append(nextId).Append(waitingId)));
    }

    private static async Task<JsonNode> ReadSnapshotTurnAsync(StreamReader reader, string turnId, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                var page = JsonNode.Parse(line[6..])!;
                return Assert.Single(page["turns"]!.AsArray(), t => t!["id"]!.ToString() == turnId)!;
            }
        }
        throw new EndOfStreamException("Expected a conversation snapshot.");
    }

    private static async Task VerifySharedAnswersAsync(HttpServerFixture site, HttpClient worker, string chat, string turn, string[] questions)
    {
        using var viewer = await CreateReaderAsync(site);
        var link = await PostAsync(site.Admin, $"{CHATS}/{chat}/share-links", new { throughTurnId = turn, clientId = "answers" });
        var share = "/api/agent/share-links/" + link["token"];
        var page = (await viewer.Client.GetFromJsonAsync<JsonObject>(share))!;
        var copy = await PostAsync(viewer, share + "/join", new { });
        var copiedChat = copy["id"]!.ToString();
        var joined = (await viewer.Client.GetFromJsonAsync<JsonObject>($"{CHATS}/{copiedChat}"))!;
        var sharedTurn = Assert.Single(page["turns"]!.AsArray())!;
        var copiedTurn = Assert.Single(joined["turns"]!.AsArray())!;
        foreach (var row in new[] { sharedTurn, copiedTurn })
        {
            Assert.DoesNotContain("private-option-detail", row.ToJsonString());
            VerifyTranscript(row["activities"]!.AsArray().Select(a => a!["userInput"]!).ToArray(), questions);
        }
        var copiedActivity = copiedTurn["activities"]![2]!;
        var answerPath = $"{CHATS}/{copiedChat}/turns/{copiedTurn["id"]}/user-input/{copiedActivity["id"]}";
        using var readOnly = await viewer.SendAsync(HttpMethod.Post, answerPath, new { kind = "skip" });
        Assert.Equal(HttpStatusCode.NotFound, readOnly.StatusCode);

        var followUp = await AddTurnAsync(viewer, copiedChat, "沿用刚才的统计口径");
        var assignment = await ClaimAsync(worker, followUp);
        using var job = JobClient(worker, assignment);
        var modelInput = (await job.GetFromJsonAsync<JsonObject>("input"))!;
        var prior = Assert.Single(modelInput["history"]!.AsArray())!;
        VerifyTranscript(prior["userInputs"]!.AsArray().Select(n => n!).ToArray(), questions);
    }

    private static void VerifyTranscript(JsonNode[] entries, string[] questions)
    {
        Assert.Equal(questions, entries.Select(item => item["question"]!.ToString()));
        Assert.All(entries, item =>
        {
            Assert.Null(item["options"]);
            Assert.Null(item["answer"]!["optionIndex"]);
        });
        Assert.Equal(SELECTED, entries[0]["answer"]!["text"]!.ToString());
        Assert.Equal(CUSTOM, entries[1]["answer"]!["text"]!.ToString());
        Assert.Equal("skip", entries[2]["answer"]!["kind"]!.ToString());
        Assert.Null(entries[2]["answer"]!["text"]);
    }

    private static async Task ConfigureAsync(HttpServerFixture site, string modelUrl = "http://127.0.0.1:1")
    {
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var response = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, MaxConcurrentJobs = 1, Provider = "Custom", Model = "test", ApiKey = "fixture", BaseUrl = modelUrl + "/v1"
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpBrowser> CreateReaderAsync(HttpServerFixture site)
    {
        var user = await site.CreateUserAsync("reader@example.test");
        await site.Context.Collection<UserAccount>("users").UpdateOneAsync(u => u.Id == user.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, new([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        var browser = site.NewBrowser();
        await browser.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        return browser;
    }

    private static async Task<string> CreateChatAsync(HttpBrowser owner) =>
        (await PostAsync(owner, CHATS, new { }))["id"]!.ToString();

    private static async Task<string> AddTurnAsync(HttpBrowser owner, string chat, string question) =>
        (await PostAsync(owner, $"{CHATS}/{chat}/turns", new { clientId = question, question }))["id"]!.ToString();

    private static async Task<JsonObject> ReadTurnAsync(HttpBrowser owner, string chat, string turn)
    {
        var page = (await owner.Client.GetFromJsonAsync<JsonObject>($"{CHATS}/{chat}"))!;
        return page["turns"]!.AsArray().Single(t => t!["id"]!.ToString() == turn)!.AsObject();
    }

    private static async Task<JsonObject> PostAsync(HttpBrowser owner, string path, object body)
    {
        using var response = await owner.SendAsync(HttpMethod.Post, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<HttpClient> RegisterAsync(HttpServerFixture site)
    {
        var registration = await PostAsync(site.Admin, "/api/transcoding/workers", new { name = "question-worker", kind = "Agent" });
        var worker = new HttpClient { BaseAddress = new(site.Address, "/api/agent-worker/") };
        worker.DefaultRequestHeaders.Add(AgentExecutionProtocol.VERSION_HEADER,
            AgentExecutionProtocol.FROZEN_PROMPTS_VERSION.ToString(System.Globalization.CultureInfo.InvariantCulture));
        worker.DefaultRequestHeaders.Add("X-Worker-Id", registration["worker"]!["id"]!.ToString());
        worker.DefaultRequestHeaders.Add("X-Worker-Secret", registration["secret"]!.ToString());
        return worker;
    }

    private static async Task<JsonObject> ClaimAsync(HttpClient worker, string expectedTurn)
    {
        using var response = await worker.PostAsync("poll", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var assignment = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(expectedTurn, assignment["jobId"]!.ToString());
        return assignment;
    }

    private static HttpClient JobClient(HttpClient worker, JsonObject assignment)
    {
        var job = new HttpClient { BaseAddress = new(worker.BaseAddress!, $"jobs/{assignment["jobId"]}/") };
        foreach (var header in worker.DefaultRequestHeaders)
        {
            job.DefaultRequestHeaders.Add(header.Key, header.Value);
        }
        job.DefaultRequestHeaders.Add("X-Worker-Attempt", assignment["attempt"]!.ToString());
        job.DefaultRequestHeaders.Add("X-Worker-Lease", assignment["lease"]!.ToString());
        return job;
    }

    private static async Task RunAsync(HttpClient worker, string turn, string workspace)
    {
        var assignment = await ClaimAsync(worker, turn);
        using var job = JobClient(worker, assignment);
        await AgentJobRunner.RunAsync(job, assignment, workspace, CancellationToken.None);
    }

    private static async Task<WebApplication> StartModelAsync(Func<JsonObject, IResult> reply)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var model = builder.Build();
        model.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            var request = (await http.Request.ReadFromJsonAsync<JsonObject>())!;
            return request["tools"] is null ? Final("统计") : reply(request);
        });
        await model.StartAsync();
        return model;
    }

    private static object Question(string question) => new
    {
        question,
        options = new[]
        {
            new { label = "按出现次数", description = "private-option-detail", recommended = false },
            new { label = SELECTED, description = "按账号统计", recommended = true }
        }
    };

    private static object Call(string name, string id, object arguments) =>
        new { id, type = "function", function = new { name, arguments = JsonSerializer.Serialize(arguments) } };

    private static IResult Calls(params object[] calls) =>
        Results.Json(new { choices = new[] { new { finish_reason = "tool_calls", message = new { role = "assistant", tool_calls = calls } } } });

    private static IResult Final(string text) =>
        Results.Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = text } } } });

    private static JsonNode ToolResult(JsonObject request, string callId)
    {
        var message = Assert.Single(request["messages"]!.AsArray(), m => m!["role"]!.ToString() == "tool" && m["tool_call_id"]!.ToString() == callId)!;
        return JsonNode.Parse(message["content"]!.ToString())!;
    }
}
