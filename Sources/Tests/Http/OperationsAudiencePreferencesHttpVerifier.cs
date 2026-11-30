using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.AI.Worker;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

internal static class OperationsAudiencePreferencesHttpVerifier
{
    internal static async Task VerifyAsync(HttpServerFixture fixture, int port, string reportPath, CancellationToken cancellationToken)
    {
        var basePath = reportPath + "/ai";
        var global = (await fixture.Admin.Client.GetFromJsonAsync<ServerSettings>("/api/settings", JsonFiles.Options, cancellationToken))!;
        global.Ai = new()
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://audience-provider.test/v1",
            Model = "mock-operations-preferences", MinimumTokens = 10000
        };
        using (var configured = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", global))
        {
            Assert.Equal(HttpStatusCode.OK, configured.StatusCode);
        }

        var member = await fixture.CreateUserAsync("operations-preference-readonly@example.test");
        using (var granted = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/admin/users/" + member.Id + "/permissions",
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_ANALYTICS }))
        {
            Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        }
        var reader = fixture.NewBrowser();
        await reader.LoginAsync(member.Email, HttpServerFixture.USER_PASSWORD);
        using (var denied = await reader.SendAsync(HttpMethod.Post, basePath, new { force = false }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using (var privateReport = await reader.SendAsync(HttpMethod.Post, basePath + "/status", new { force = false }))
        {
            Assert.Equal(HttpStatusCode.NotFound, privateReport.StatusCode);
        }

        var (legacy, _) = await CreateWorkerAsync(fixture, "Legacy preferences test worker", cancellationToken);
        var (node, secret) = await CreateWorkerAsync(fixture, "Audience preferences test worker", cancellationToken);
        using var settings = new WorkerSettingsStore(Path.Combine(fixture.DirectoryPath, "audience-worker.json"), "AI");
        var options = new WorkerConnectionOptions
        {
            ApiBaseUrl = fixture.Address.AbsoluteUri, ControlHost = "127.0.0.1", ControlPort = port,
            ControlUseTls = false, WorkerId = node.Id, Secret = secret
        };
        await settings.SaveAsync(new() { Worker = options, Configuration = node.Configuration }, cancellationToken);
        var group = await QueueAsync(fixture.Admin, basePath, null, false);
        using (var generic = await fixture.Admin.SendAsync(HttpMethod.Post, "/api/ai/jobs/" + group.Id + "/cancel", new { }))
        {
            Assert.Equal(HttpStatusCode.NotFound, generic.StatusCode);
        }
        var coordinator = fixture.App.Services.GetRequiredService<TranscodingCoordinator>();
        var legacyState = await coordinator.HeartbeatAsync(legacy.Id, new()
        {
            AppliedConfigurationRevision = legacy.ConfigurationRevision,
            Capabilities = new() { AiExecutionVersion = 1 },
            Telemetry = new() { FreeBytes = long.MaxValue }
        }, cancellationToken);
        Assert.Empty(legacyState.AiAssignments);

        var requests = new ConcurrentQueue<JsonObject>();
        var logs = new ConcurrentQueue<string>();
        var invalidReference = false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var runtime = new AiWorkerRuntime(options, settings, logs.Enqueue,
            providerHandlerFactory: () => new AiWorkerTestHttpHandler(respond: async (request, token) =>
            {
                var payload = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!;
                requests.Enqueue(payload);
                return Respond(invalidReference);
            })).RunAsync(lifetime.Token);
        try
        {
            var result = await WaitAsync(fixture.Admin, basePath, group.Id, "Completed", logs, cancellationToken);
            Assert.NotNull(result.Result);
            Assert.Equal("m1", Assert.Single(Assert.Single(result.Result.Findings).EvidenceIds));
            Assert.Equal("m1", Assert.Single(result.Evidence!).Id);
            Assert.Equal(17, result.Job!.PromptTokens);
            Assert.Equal(9, result.Job.CompletionTokens);
            using var genericList = await fixture.Admin.Client.GetAsync("/api/ai/jobs", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, genericList.StatusCode);
            Assert.DoesNotContain(group.Id, await genericList.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);

            var personal = await QueueAsync(fixture.Admin, basePath, "42", false);
            Assert.NotEqual(group.Id, personal.Id);
            await WaitAsync(fixture.Admin, basePath, personal.Id, "Completed", logs, cancellationToken);
            Assert.Equal(2, requests.Count);
            foreach (var request in requests)
            {
                var content = request["messages"]!.AsArray().Single(message => message?["role"]?.GetValue<string>() == "user")!["content"]!.GetValue<string>();
                var payload = JsonNode.Parse(content)!;
                var samples = payload["evidence"]!.AsArray().Where(item => item?["kind"]?.GetValue<string>() == "Danmu").ToArray();
                Assert.NotEmpty(samples);
                Assert.All(samples, sample =>
                {
                    Assert.Equal("喜欢直播配乐 @PrivateViewer audience-private@example.test UID: 42", sample!["text"]!.GetValue<string>());
                    Assert.Null(sample["userName"]);
                });
                Assert.Null(payload["uid"]);
            }

            invalidReference = true;
            var invalid = await QueueAsync(fixture.Admin, basePath, "42", true);
            var rejected = await WaitAsync(fixture.Admin, basePath, invalid.Id, "Failed", logs, cancellationToken);
            Assert.Null(rejected.Result);
        }
        finally
        {
            await lifetime.CancelAsync();
            try
            {
                await runtime.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
            }
        }

        var queued = await QueueAsync(fixture.Admin, basePath, null, true);
        using var cancelled = await fixture.Admin.SendAsync(HttpMethod.Post, basePath + "/" + queued.Id + "/cancel", new { });
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        await WaitAsync(fixture.Admin, basePath, queued.Id, "Cancelled", logs, cancellationToken);
    }

    private static async Task<(TranscodeWorker Worker, string Secret)> CreateWorkerAsync(HttpServerFixture fixture, string name,
        CancellationToken cancellationToken)
    {
        var service = fixture.App.Services.GetRequiredService<TranscodeWorkerService>();
        var (worker, secret) = await service.CreateAsync(name, "AI", cancellationToken);
        var limits = worker.Configuration with { TempDirectory = Path.Combine(fixture.DirectoryPath, worker.Id), MinimumFreeBytes = 0 };
        return (await service.UpdateAsync(worker.Id, worker.Name, true, limits, worker.ConfigurationRevision, cancellationToken), secret);
    }

    private static async Task<AiAnalysisJobSummary> QueueAsync(HttpBrowser browser, string path, string? uid, bool force)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, path, new { uid, force });
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AiAudiencePreferencesStatus>())!.Job!;
    }

    private static async Task<AiAudiencePreferencesStatus> WaitAsync(HttpBrowser browser, string path, string id, string expected,
        ConcurrentQueue<string> logs, CancellationToken cancellationToken)
    {
        while (true)
        {
            var status = (await browser.Client.GetFromJsonAsync<AiAudiencePreferencesStatus>(path + "/" + id, cancellationToken))!;
            if (status.Job!.State is "Completed" or "Failed" or "Cancelled" or "Interrupted" or "Partial")
            {
                Assert.True(status.Job.State == expected, status.Job.State + " " + status.Job.ErrorCode + "\n" + string.Join('\n', logs));
                return status;
            }
            await Task.Delay(150, cancellationToken);
        }
    }

    private static HttpResponseMessage Respond(bool invalidReference)
    {
        var arguments = JsonSerializer.Serialize(new
        {
            overview = "本期互动集中于所选房间。",
            limitations = new[] { "仅描述当前报告范围。" },
            findings = new[] { new { category = "Room", summary = "样本有跨房间互动。", evidenceIds = new[] { invalidReference ? "unknown" : "m1" } } }
        });
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                choices = new[] { new
                {
                    message = new
                    {
                        role = "assistant",
                        tool_calls = new[] { new { id = "preferences", type = "function", function = new { name = "submit_audience_preferences", arguments } } }
                    },
                    finish_reason = "tool_calls"
                } },
                usage = new { prompt_tokens = 17, completion_tokens = 9, total_tokens = 26 }
            })
        };
    }
}
