using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Diagnostics;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证分析节点的独立勋章采样租约、平台可见范围和凭据边界。</summary>
public sealed class AudienceMedalWorkerTests
{
    private static WorkerConnectionOptions Options => new() { ApiBaseUrl = "https://coordinator.example", WorkerId = "analyst", Secret = "worker-key" };

    [Theory]
    [InlineData(42)]
    [InlineData(123)]
    public async Task CollectsPublicMedalsAndRetriesOnlyTheResultSubmission(long responseUid)
    {
        var assignment = new AudienceMedalAssignment("job-1", "42", "lease-token", DateTime.UtcNow.AddMinutes(2));
        var credentials = new AudienceMedalCredentials("123", "SESSDATA=account-session");
        var completions = 0;
        var platformCalls = 0;
        using var transport = new AudienceMedalWorkerTransport(Options, new AiWorkerTestHttpHandler(respond: async (request, ct) =>
        {
            Assert.Equal("coordinator.example", request.RequestUri!.Host);
            Assert.Equal("Bearer worker-key", request.Headers.Authorization!.ToString());
            Assert.Equal("analyst", Assert.Single(request.Headers.GetValues("X-Worker-Id")));
            Assert.False(request.Headers.Contains("Cookie"));
            if (request.RequestUri.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.False(request.Headers.Contains("X-Medal-Lease-Token"));
                return Json(assignment);
            }
            Assert.Equal("lease-token", Assert.Single(request.Headers.GetValues("X-Medal-Lease-Token")));
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/worker/analytics/medals/job-1/credentials", request.RequestUri.AbsolutePath);
                return Json(credentials);
            }
            Assert.Equal("/api/worker/analytics/medals/job-1/complete", request.RequestUri.AbsolutePath);
            var body = await request.Content!.ReadAsStringAsync(ct);
            Assert.DoesNotContain(credentials.Cookie, body, StringComparison.Ordinal);
            Assert.DoesNotContain("platformPrivateField", body, StringComparison.Ordinal);
            var result = JsonSerializer.Deserialize<AudienceMedalWorkerResult>(body, WorkerProtocol.JsonOptions)!;
            Assert.Equal("Complete", result.Status);
            Assert.Equal(new AudienceMedalWorkerBadge("9007199254740993", "主播", "海盐", 32, true), Assert.Single(result.Medals));
            return new(++completions == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
        }));
        using var reader = new AudienceMedalWallReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            platformCalls++;
            Assert.Equal("https://api.live.bilibili.com/xlive/web-ucenter/user/MedalWall?target_id=42", request.RequestUri!.ToString());
            Assert.Equal(credentials.Cookie, Assert.Single(request.Headers.GetValues("Cookie")));
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("X-Medal-Lease-Token"));
            Assert.False(request.Headers.Contains("X-Worker-Id"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$$"""
                {"code":0,"data":{"uid":{{{responseUid}}},"count":1,"close_space_medal":0,"only_show_wearing":0,"list":[
                  {"target_name":"主播","platformPrivateField":"omit","medal_info":{"target_id":9007199254740993,"medal_name":"海盐","level":32,"wearing_status":1}}
                ]}}
                """) });
        }));
        Assert.Null(await new AudienceMedalSampling(transport, reader).RunOnceAsync(default));
        Assert.Equal(1, platformCalls);
        Assert.Equal(2, completions);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PollsAfterShortRequestIntervalsWithinTheSameHeartbeat(double seconds)
    {
        var claims = 0;
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var elapsed = Stopwatch.StartNew();
        using var coordinator = new AudienceMedalWorkerTransport(Options, new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                if (++claims == 1)
                {
                    return Task.FromResult(Json(new AudienceMedalAssignment("job", "42", "token", DateTime.UtcNow.AddMinutes(2))));
                }
                idle.TrySetResult();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (request.Method == HttpMethod.Get)
            {
                elapsed.Restart();
                return Task.FromResult(Json(new { accountUid = "7", cookie = "cookie", requestIntervalSeconds = seconds }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        using var wall = new AudienceMedalWallReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(Json(new { code = 0, data = new { close_space_medal = 1 } }))));
        using var transport = new AnalyticsExecutionTransport(Options);
        using var workspace = new AnalyticsWorkspace("test", _ => { });
        var runtime = new AnalyticsWorkerRuntime(_ => { }, new(), workspace, transport, new(coordinator, wall));
        using var stopping = new CancellationTokenSource();
        var heartbeat = runtime.WaitForNextHeartbeatAsync(TimeSpan.FromMinutes(1), stopping.Token);
        try
        {
            await idle.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(10));
            Assert.False(heartbeat.IsCompleted);
            Assert.Equal(2, claims);
        }
        finally
        {
            await stopping.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
            await runtime.StopAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptyAndExpiredAssignmentsNeverFetchCredentials(bool expired)
    {
        var requests = 0;
        using var transport = new AudienceMedalWorkerTransport(Options, new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            requests++;
            Assert.EndsWith("/claim", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(expired
                ? Json(new AudienceMedalAssignment("old", "42", "old-token", DateTime.UtcNow.AddSeconds(-1)))
                : new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        using var wall = new AudienceMedalWallReader(new AiWorkerTestHttpHandler(respond: (_, _) => throw new InvalidOperationException()));
        await new AudienceMedalSampling(transport, wall).RunOnceAsync(default);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ReportsPlatformCooldownWithoutExposingTheResponseBody()
    {
        using var wall = new AudienceMedalWallReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(1200));
            return Task.FromResult(response);
        }));
        var result = await wall.ReadAsync("42", new("7", "cookie"), default);
        Assert.Equal("RateLimited", result.Status);
        Assert.Equal(1200, result.RetryAfterSeconds);
        Assert.Empty(result.Medals);
    }

    [Theory]
    [InlineData("""{"code":0,"data":{"count":0,"list":[],"close_space_medal":0,"only_show_wearing":0}}""", false, "Complete", null)]
    [InlineData("""{"code":0,"data":{"count":3,"list":[],"close_space_medal":0,"only_show_wearing":0}}""", false, "Partial", null)]
    [InlineData("""{"code":0,"data":{"count":1,"list":[{"medal_info":{"target_id":2,"medal_name":"x","level":1001}}],"close_space_medal":0,"only_show_wearing":0}}""", false, "Partial", null)]
    [InlineData("""{"code":0,"data":{"list":[]}}""", true, "Failed", "VisibilityUnknown")]
    [InlineData("""{"code":0,"data":{"list":[],"uid":"77"}}""", false, "Failed", "InvalidResponse")]
    [InlineData("""{"code":0,"data":{"uid":123,"list":[],"count":0}}""", false, "Failed", "VisibilityUnknown")]
    [InlineData("""{"code":0,"data":{"uid":123,"close_space_medal":1,"list":[{}]}}""", false, "Hidden", null)]
    [InlineData("""{"code":0,"data":{"uid":123,"close_space_medal":0,"only_show_wearing":1,"list":[{"medal_info":{"target_id":9,"level":20,"medal_name":"hidden","wearing_status":0}}]}}""", false, "WornOnly", null)]
    [InlineData("""{"code":0,"data":{"close_space_medal":1,"list":[{}]}}""", true, "Hidden", null)]
    [InlineData("""{"code":0,"data":{"only_show_wearing":1,"close_space_medal":0,"list":[{"medal_info":{"target_id":2,"medal_name":"hidden","level":10,"wearing_status":0}}]}}""", true, "WornOnly", null)]
    [InlineData("""{"code":-101}""", false, "AccountUnavailable", null)]
    [InlineData("""{"code":-352}""", false, "RateLimited", null)]
    [InlineData("""{"code":-429}""", false, "RateLimited", null)]
    public async Task RespectsVisibilityAndReportsIncompleteOrUnavailableWalls(string json, bool ownWall, string status, string? error)
    {
        using var reader = new AudienceMedalWallReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) })));

        var result = await reader.ReadAsync("42", new(ownWall ? "42" : "123", "SESSDATA=fixture"), default);

        Assert.Equal(status, result.Status);
        Assert.Equal(error, result.Error);
        Assert.Empty(result.Medals);
    }

    private static HttpResponseMessage Json<T>(T body) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: WorkerProtocol.JsonOptions) };
}
