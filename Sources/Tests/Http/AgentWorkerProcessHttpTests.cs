using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Agent.Worker.Hosting;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证独立 Agent 节点进程的注册、模型请求、租约与本机工作区。</summary>
public sealed class AgentWorkerProcessHttpTests
{
    /// <summary>从运行命令启动节点，用同一组合验证开发程序集及自包含发布包。</summary>
    [MongoHttpFact]
    public Task RegisteredProcessClaimsTurnAndUsesConfiguredWorkspace() => VerifyWorkerAsync(false);

    /// <summary>实际等待超过 35 秒的主站工具，确认心跳、模型空闲超时和主动停止独立生效。</summary>
    [MongoHttpFact]
    public Task SlowCoordinatorToolPreservesLeaseAndSeparateModelAndStopDeadlines() => VerifyWorkerAsync(true);

    private static async Task VerifyWorkerAsync(bool slowTool)
    {
        using var ports = new TranscodingTestCertificate();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(slowTool ? 110 : 50));
        var ct = limit.Token;
        var heartbeats = 0;
        var toolCalls = 0;
        var delayDraft = 0;
        var slowDrafts = 0;
        var elapsed = new Stopwatch();
        await using var site = await HttpServerFixture.CreateWithPipelineAsync(app =>
        {
            if (slowTool)
            {
                app.Use(async (ctx, next) =>
                {
                    var path = ctx.Request.Path.Value ?? "";
                    if (path.StartsWith("/api/agent-worker/jobs/", StringComparison.Ordinal))
                    {
                        if (path.Contains("/tools/", StringComparison.Ordinal))
                        {
                            Interlocked.Increment(ref toolCalls);
                            elapsed.Start();
                            await Task.Delay(TimeSpan.FromSeconds(37), ctx.RequestAborted);
                            elapsed.Stop();
                        }
                        if (path.EndsWith("/heartbeat", StringComparison.Ordinal) && elapsed.IsRunning)
                        {
                            Interlocked.Increment(ref heartbeats);
                        }
                        if (path.EndsWith("/progress", StringComparison.Ordinal) && Interlocked.Exchange(ref delayDraft, 0) == 1)
                        {
                            Interlocked.Increment(ref slowDrafts);
                            await Task.Delay(TimeSpan.FromSeconds(3), ctx.RequestAborted);
                        }
                    }
                    await next(ctx);
                });
            }
        }, "--TranscodingControl:Enabled", "true",
            "--TranscodingControl:ListenAddress", "127.0.0.1", "--TranscodingControl:Port", ports.ControlPort.ToString(CultureInfo.InvariantCulture));
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var model = builder.Build();
        var requests = 0;
        var titles = 0;
        var stopStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowModelRequests = 0;
        model.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
        {
            Assert.False(ctx.Request.Headers.ContainsKey("X-Worker-Secret"));
            Assert.False(ctx.Request.Headers.ContainsKey("X-Worker-Lease"));
            var input = await ctx.Request.ReadFromJsonAsync<JsonObject>();
            if (input!["tools"] is null)
            {
                Interlocked.Increment(ref titles);
                return Results.Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = "采样总结" } } } });
            }
            var prompt = input["messages"]![1]!["content"]!.ToString();
            var waitForStop = prompt.Contains("user-stop", StringComparison.Ordinal);
            if (waitForStop || prompt.Contains("model-timeout", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref slowModelRequests);
                using var subscription = waitForStop ? ctx.RequestAborted.Register(() => stopObserved.TrySetResult()) : default;
                if (waitForStop)
                {
                    stopStarted.TrySetResult();
                }
                await Task.Delay(Timeout.InfiniteTimeSpan, ctx.RequestAborted);
            }
            if (Interlocked.Increment(ref requests) == 1)
            {
                var calls = slowTool
                    ? new[] { new { id = "list", type = "function", function = new { name = "list_sessions", arguments = "{}" } } }
                    : [
                        new { id = "write", type = "function", function = new { name = "write_file", arguments = """{"path":"probe.txt","text":"package workspace"}""" } },
                        new { id = "read", type = "function", function = new { name = "read_file", arguments = """{"path":"probe.txt"}""" } }
                    ];
                return Results.Json(new { choices = new[] { new { finish_reason = "tool_calls", message = new
                {
                    role = "assistant", tool_calls = calls
                } } } });
            }
            if (slowTool)
            {
                Volatile.Write(ref delayDraft, 1);
                ctx.Response.ContentType = "text/event-stream";
                await ctx.Response.WriteAsync("data: {\"choices\":[{\"delta\":{\"content\":\"已完成采样。\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n");
                return Results.Empty;
            }
            return Results.Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = "已完成采样。" } } } });
        });
        await model.StartAsync(ct);
        await ConfigureModelAsync(slowTool ? 1 : 180);

        var created = await PostAsync("/api/transcoding/workers", new { name = "process", kind = "Agent" });
        var workerId = created["worker"]!["id"]!.ToString();
        var root = Path.Combine(site.DirectoryPath, "Agent 工作区");
        var config = Path.Combine(site.DirectoryPath, "agent.json");
        var executable = Environment.GetEnvironmentVariable("YLR_TEST_AGENT_WORKER");
        using (var store = new WorkerSettingsStore(config, "Agent"))
        {
            var connection = new WorkerConnectionOptions
            {
                ApiBaseUrl = site.Address.AbsoluteUri, ControlHost = "127.0.0.1", ControlPort = ports.ControlPort,
                ControlUseTls = false, WorkerId = workerId, Secret = created["secret"]!.ToString()
            };
            var python = string.IsNullOrEmpty(executable) ? FindPython() : "";
            await store.SaveAsync(new() { Worker = connection, Configuration = store.Current.Configuration with
            {
                PythonExecutable = python, PythonWorkDirectory = root, MinimumFreeBytes = 0
            } }, ct);
        }
        var conversation = await PostAsync("/api/agent/conversations", new { });
        var id = conversation["id"]!.ToString();
        var turn = await PostAsync($"/api/agent/conversations/{id}/turns", new { clientId = "process-test", question = "请总结。" });
        var turnId = turn["id"]!.ToString();
        var launch = new ProcessStartInfo(executable ?? "dotnet") { UseShellExecute = false };
        if (string.IsNullOrEmpty(executable))
        {
            launch.ArgumentList.Add(typeof(AgentApplication).Assembly.Location);
        }
        launch.ArgumentList.Add("run");
        launch.ArgumentList.Add("--config");
        launch.ArgumentList.Add(config);
        using var child = Process.Start(launch)!;
        try
        {
            var turns = site.Context.Collection<AgentTurn>("agent_turns");
            AgentTurn current;
            do
            {
                Assert.False(child.HasExited, "Agent Worker exited before writing the answer.");
                await Task.Delay(150, ct);
                current = await turns.Find(item => item.Id == turnId).SingleAsync(ct);
            } while (current.State is "Queued" or "Running");
            Assert.True(current.State == "Completed", $"{current.State}: {current.Error}");
            Assert.Equal("已完成采样。", current.Draft);
            Assert.Equal(2, requests);
            while (!await site.Context.Collection<AgentConversation>("agent_conversations").Find(c => c.Id == id && c.Title == "采样总结").AnyAsync(ct))
            {
                await Task.Delay(100, ct);
            }
            Assert.Equal(1, titles);
            var worker = await site.Context.Collection<TranscodeWorker>("transcodeWorkers").Find(item => item.Id == workerId).SingleAsync(ct);
            Assert.NotNull(worker.LastSeenAtUtc);
            Assert.True(worker.Capabilities.AgentExecutionVersion >= 2);
            Assert.Equal(worker.ConfigurationRevision, worker.AppliedConfigurationRevision);
            Assert.Equal(root, worker.Configuration.PythonWorkDirectory);
            Assert.Single(Directory.EnumerateDirectories(root, id, SearchOption.AllDirectories));
            if (!slowTool)
            {
                Assert.Equal(new[] { "write_file", "read_file" }, current.Activities.Select(a => a.Name));
                Assert.All(current.Activities, a => Assert.Equal("Completed", a.State));
                Assert.Contains("package workspace", current.Activities[^1].Output);
            }
            if (slowTool)
            {
                Assert.True(elapsed.Elapsed > TimeSpan.FromSeconds(35));
                Assert.Equal(1, toolCalls);
                Assert.Equal(1, slowDrafts);
                Assert.True(heartbeats >= 3);
                Assert.Equal("Completed", Assert.Single(current.Activities).State);

                await ConfigureModelAsync(0);
                var stopChat = (await PostAsync("/api/agent/conversations", new { }))["id"]!.ToString();
                var stopTurn = (await PostAsync($"/api/agent/conversations/{stopChat}/turns", new { clientId = "stop", question = "user-stop" }))["id"]!.ToString();
                await stopStarted.Task.WaitAsync(ct);
                var stopped = await PostAsync($"/api/agent/conversations/{stopChat}/turns/{stopTurn}/stop", new { });
                Assert.Equal("Stopped", stopped["state"]!.ToString());
                await stopObserved.Task.WaitAsync(TimeSpan.FromSeconds(12), ct);

                await ConfigureModelAsync(1);
                var timeoutChat = (await PostAsync("/api/agent/conversations", new { }))["id"]!.ToString();
                var timeoutTurn = (await PostAsync($"/api/agent/conversations/{timeoutChat}/turns", new { clientId = "timeout", question = "model-timeout" }))["id"]!.ToString();
                while (!await turns.Find(item => item.Id == timeoutTurn && item.State == "Interrupted").AnyAsync(ct))
                {
                    await Task.Delay(100, ct);
                }
                Assert.Equal("AI_REQUEST_TIMEOUT", (await turns.Find(item => item.Id == timeoutTurn).SingleAsync(ct)).Error);
                Assert.Equal(2, slowModelRequests);
            }
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
            await child.WaitForExitAsync();
        }

        async Task<JsonObject> PostAsync(string path, object payload)
        {
            using var response = await site.Admin.SendAsync(HttpMethod.Post, path, payload);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        }

        async Task ConfigureModelAsync(int timeout)
        {
            using var setting = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
            {
                Enabled = true, Provider = "Custom", Model = "test", ApiKey = "model-only", BaseUrl = model.Urls.Single() + "/v1",
                RequestTimeoutSeconds = timeout
            });
            setting.EnsureSuccessStatusCode();
        }
    }

    private static string FindPython()
    {
        var name = OperatingSystem.IsWindows() ? "python.exe" : "python3";
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return directories.Select(directory => Path.Combine(directory, name)).First(File.Exists);
    }
}
