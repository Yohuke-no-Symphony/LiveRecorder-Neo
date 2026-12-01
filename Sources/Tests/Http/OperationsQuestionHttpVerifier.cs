using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

internal static class OperationsQuestionHttpVerifier
{
    private const string DRAFT = "[[room:1]] accounts";
    private const string ANSWER = DRAFT + " for one matched user [1].";

    internal static async Task<string> VerifyAsync(HttpServerFixture fixture, int port, string reportPath, CancellationToken cancellationToken)
    {
        var settings = (await fixture.Admin.Client.GetFromJsonAsync<ServerSettings>("/api/settings", JsonFiles.Options, cancellationToken))!;
        settings.Ai = new()
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://question-provider.test/v1", Model = "mock-operations-questions",
            MinimumTokens = 10000, MaxConcurrentJobs = 1, MaxModelRequests = 4, RequestTimeoutSeconds = 20
        };
        using (var response = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", settings))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var path = reportPath + "/ai/turns";
        var question = new { clientTurnId = Guid.NewGuid().ToString("N"), question = "What share did multi-room users contribute?" };
        var queued = await PostAsync(fixture.Admin, path, question, cancellationToken);
        Assert.Equal("Queued", queued.State);
        Assert.Equal(queued.Id, (await PostAsync(fixture.Admin, path, question, cancellationToken)).Id);
        var turnPath = path + "/" + queued.Id;
        var (legacy, _) = await OperationsAudiencePreferencesHttpVerifier.CreateWorkerAsync(fixture, "Legacy question worker", cancellationToken);
        var coordinator = fixture.App.Services.GetRequiredService<TranscodingCoordinator>();
        var oldHeartbeat = await coordinator.HeartbeatAsync(legacy.Id, new()
        {
            AppliedConfigurationRevision = legacy.ConfigurationRevision,
            Capabilities = new() { AiExecutionVersion = AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION },
            Telemetry = new() { FreeBytes = long.MaxValue }
        }, cancellationToken);
        Assert.Empty(oldHeartbeat.AiAssignments);

        var (worker, secret) = await OperationsAudiencePreferencesHttpVerifier.CreateWorkerAsync(fixture, "Question worker", cancellationToken);
        using var workerSettings = new WorkerSettingsStore(Path.Combine(fixture.DirectoryPath, "question-worker.json"), "AI");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var logs = new ConcurrentQueue<string>();
        var providerStream = new Pipe();
        var requests = new ConcurrentQueue<JsonObject>();
        var callIndex = 0;
        var runtime = await OperationsAudiencePreferencesHttpVerifier.StartWorkerAsync(fixture, port, worker, secret, workerSettings,
            logs, RespondAsync, lifetime.Token);
        try
        {
            var waiting = await WaitAsync(turnPath, "AwaitingReply");
            var clarification = Assert.IsType<OperationsQuestionClarification>(waiting.Clarification);
            Assert.Equal("Which measure?", clarification.Question);
            Assert.Equal("Observed revenue", Assert.Single(clarification.Options));
            var firstActivity = Assert.Single(waiting.Activities);
            Assert.Equal("request_clarification", firstActivity.Tool);
            Assert.Equal("Completed", firstActivity.State);
            Assert.Contains("waitingForReply", firstActivity.OutputJson);
            var jobs = fixture.Context.Collection<AiAnalysisJob>("ai_analysis_jobs");
            var paused = await jobs.Find(job => job.Id == queued.Id).SingleAsync(cancellationToken);
            Assert.NotNull(paused.ActiveKey);
            Assert.Null(paused.LeaseOwner);
            Assert.Null(paused.LeaseUntilUtc);

            var reader = await fixture.CreateUserAsync("question-readonly@example.test");
            using (var granted = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{reader.Id}/permissions",
                new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS }))
            {
                Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
            }
            using var other = fixture.NewBrowser();
            await other.LoginAsync(reader.Email, HttpServerFixture.USER_PASSWORD);
            using (var privateStream = await other.Client.GetAsync(turnPath + "/events", HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.NotFound, privateStream.StatusCode);
            }

            var reply = new { clientReplyId = Guid.NewGuid().ToString("N"), clarificationId = clarification.Id, reply = "Observed revenue" };
            var resumed = await PostAsync(fixture.Admin, turnPath + "/reply", reply, cancellationToken);
            Assert.Equal(queued.Id, resumed.Id);
            Assert.Equal(queued.Id, (await PostAsync(fixture.Admin, turnPath + "/reply", reply, cancellationToken)).Id);
            await ReadDraftAsync(fixture.Admin, turnPath, cancellationToken);
            var running = await fixture.Admin.Client.GetFromJsonAsync<OperationsAiQuestionTurn>(turnPath, JsonFiles.Options, cancellationToken);
            Assert.Equal("Running", running!.State);
            Assert.Equal(DRAFT, running.Draft);
            Assert.Null(running.Answer?.Clarification);
            Assert.Equal("Observed revenue", Assert.Single(running.Replies).Reply);
            await providerStream.Writer.WriteAsync(Encoding.UTF8.GetBytes(Frame(" for one matched user [1].") +
                "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":4}}\n\ndata: [DONE]\n\n"), cancellationToken);
            await providerStream.Writer.CompleteAsync();

            var completed = await WaitAsync(turnPath, "Completed");
            Assert.Equal(ANSWER, completed.Answer?.Text);
            Assert.Equal(Assert.Single(completed.Answer!.EvidenceIds), Assert.Single(completed.Evidence).Id);
            Assert.Contains(completed.RoomAliases, alias => alias is { Alias: "[[room:1]]", RoomId: "123" });
            Assert.Collection(completed.Activities, entry => Assert.Equal("request_clarification", entry.Tool),
                entry => Assert.Equal("read_report_analytics", entry.Tool), entry => Assert.Equal("prepare_operations_answer", entry.Tool));
            var answerJob = await jobs.Find(job => job.Id == queued.Id).SingleAsync(cancellationToken);
            Assert.Equal(paused.Attempt + 1, answerJob.Attempt);
            Assert.Equal(4, answerJob.ModelRequests);
            Assert.Equal(44, answerJob.PromptTokens);
            Assert.Equal(16, answerJob.CompletionTokens);

            var followup = await PostAsync(fixture.Admin, path, new { clientTurnId = Guid.NewGuid().ToString("N"), question = "Use the previous measure?" }, cancellationToken);
            var followupPath = path + "/" + followup.Id;
            await WaitAsync(followupPath, "AwaitingReply");
            Assert.Equal(5, requests.Count);
            var prompt = requests.Last()["messages"]![1]!["content"]!.GetValue<string>();
            Assert.Contains(question.question, prompt);
            Assert.Contains(ANSWER, prompt);
            Assert.Contains(reply.reply, prompt);
            using var cancelled = await fixture.Admin.SendAsync(HttpMethod.Post, followupPath + "/cancel", new { });
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
            var history = await fixture.Admin.Client.GetFromJsonAsync<OperationsAiQuestionHistory>(path, JsonFiles.Options, cancellationToken);
            Assert.Equal(new[] { "Completed", "Cancelled" }, history!.Turns.Select(turn => turn.State));
            return turnPath;
        }
        finally
        {
            await OperationsAudiencePreferencesHttpVerifier.StopWorkerAsync(lifetime, runtime);
            await providerStream.Writer.CompleteAsync();
        }

        async Task<OperationsAiQuestionTurn> WaitAsync(string url, string expected)
        {
            while (true)
            {
                var turn = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAiQuestionTurn>(url, JsonFiles.Options, cancellationToken))!;
                if (turn.State == expected)
                {
                    return turn;
                }
                Assert.True(turn.State is "Queued" or "Running", $"{turn.State} {turn.ErrorCode}\n{string.Join('\n', logs)}");
                await Task.Delay(150, cancellationToken);
            }
        }

        async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject();
            requests.Enqueue(body);
            switch (Interlocked.Increment(ref callIndex))
            {
                case 1:
                case 5:
                    return Tool("request_clarification", new { question = "Which measure?", options = new[] { "Observed revenue" } });
                case 2:
                    return Tool("read_report_analytics", new { dataSet = "multiRoomShares", requiredRooms = new[] { "[[room:1]]" } });
                case 3:
                    var previous = JsonNode.Parse(body["messages"]!.AsArray().Last()!["content"]!.GetValue<string>());
                    var evidence = previous!["evidenceId"]!.GetValue<string>();
                    Assert.Equal(1, previous["data"]!["matchingUsers"]!.GetValue<int>());
                    return Tool("prepare_operations_answer", new { evidenceIds = new[] { evidence } });
                case 4:
                    Assert.True(body["stream"]!.GetValue<bool>());
                    Assert.Null(body["tools"]);
                    await providerStream.Writer.WriteAsync(Encoding.UTF8.GetBytes(Frame(DRAFT)), token);
                    return new(HttpStatusCode.OK)
                    {
                        Content = new StreamContent(providerStream.Reader.AsStream())
                        {
                            Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") }
                        }
                    };
                default:
                    throw new InvalidOperationException("Unexpected provider request.");
            }
        }
    }

    private static async Task<OperationsAiQuestionTurn> PostAsync(HttpBrowser browser, string path, object body, CancellationToken cancellationToken)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, path, body);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(cancellationToken));
        return (await response.Content.ReadFromJsonAsync<OperationsAiQuestionTurn>(JsonFiles.Options, cancellationToken))!;
    }

    private static async Task ReadDraftAsync(HttpBrowser browser, string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await browser.Client.GetAsync(path + "/events", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal) && JsonNode.Parse(line[6..])?["draft"]?.GetValue<string>() == DRAFT)
            {
                return;
            }
        }
        Assert.Fail("The report event stream closed before receiving the live answer draft.");
    }

    private static string Frame(string text) => "data: " + new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text, ["reasoning_content"] = "private" } })
    }.ToJsonString() + "\n\n";

    private static HttpResponseMessage Tool(string name, object arguments)
    {
        var call = new { id = name, type = "function", function = new { name, arguments = JsonSerializer.Serialize(arguments, JsonFiles.Options) } };
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                choices = new[] { new { finish_reason = "tool_calls", message = new { role = "assistant", tool_calls = new[] { call } } } },
                usage = new { prompt_tokens = 11, completion_tokens = 4 }
            })
        };
    }
}
