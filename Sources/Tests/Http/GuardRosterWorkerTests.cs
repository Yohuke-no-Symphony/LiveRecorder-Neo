using System.Net;
using System.Net.Http.Json;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证公开榜单协议、未知字段及分页请求与节点身份隔离。</summary>
public sealed class GuardRosterWorkerTests
{
    [Fact]
    public async Task PreservesLargeUidsAndUnknownValuesAndDeduplicatesRepeatedTopThree()
    {
        var result = await ReadPageAsync("""
            {"code":0,"data":{"typ":1,"info":{"num":2,"page":1,"now":1},
             "top3":[{"ruid":7,"rank":1,"accompany":899,"uinfo":{"uid":9007199254740993,"base":{"name":"舰长","face":"//i0.hdslb.com/bfs/face/guard.jpg"},"guard":{"level":3}}}],
             "list":[{"ruid":7,"rank":1,"accompany":899,"uinfo":{"uid":"9007199254740993","guard":{"level":3}}},
                     {"ruid":7,"rank":2,"uinfo":{"uid":42,"base":{"name":"未知","face":"https://outside.example/face.jpg"},"guard":{"level":99}}}]}}
            """);
        Assert.Equal("Complete", result.Status);
        Assert.Equal(2, result.Members.Length);
        var known = Assert.Single(result.Members, row => row.Uid == "9007199254740993");
        Assert.Equal("舰长", known.UserName);
        Assert.Equal("https://i0.hdslb.com/bfs/face/guard.jpg", known.AvatarUrl);
        Assert.Equal(3, known.GuardLevel);
        Assert.Equal(899, known.AccompanyDays);
        var unknown = Assert.Single(result.Members, row => row.Uid == "42");
        Assert.Null(unknown.AvatarUrl);
        Assert.Null(unknown.GuardLevel);
        Assert.Null(unknown.AccompanyDays);
    }

    [Theory]
    [InlineData("""{"code":0,"data":{"info":{"num":0,"page":0,"now":1},"top3":null,"list":null}}""", "Complete")]
    [InlineData("""{"code":0,"data":{"info":{"num":0,"page":0,"now":1},"top3":[],"list":[]}}""", "Complete")]
    [InlineData("""{"code":0,"data":{"info":{"num":3,"page":1,"now":1},"top3":null,"list":null}}""", "Failed")]
    [InlineData("""{"code":0,"data":{"info":{"num":1,"page":1,"now":2},"top3":[],"list":[]}}""", "Failed")]
    [InlineData("""{"code":0,"data":{"typ":3,"info":{"num":0,"page":1,"now":1},"top3":[],"list":[]}}""", "Failed")]
    [InlineData("""{"code":0,"data":{"info":{"num":1,"page":1001,"now":1},"top3":[],"list":[]}}""", "Failed")]
    [InlineData("""{"code":-352,"message":"private platform error"}""", "RateLimited")]
    [InlineData("""{"code":-101}""", "Failed")]
    [InlineData("""[]""", "Failed")]
    public async Task DistinguishesValidEmptyRostersFromIncompleteAndWrongScopeResponses(string json, string status)
    {
        var result = await ReadPageAsync(json);
        Assert.Equal(status, result.Status);
        Assert.Empty(result.Members);
    }

    [Fact]
    public async Task RequestsNoCookiesAndRetriesOnlyResultDelivery()
    {
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "key" };
        var completions = 0;
        var platformCalls = 0;
        using var transport = new GuardRosterWorkerTransport(options, new AiWorkerTestHttpHandler(respond: async (request, ct) =>
        {
            Assert.Equal("Bearer key", request.Headers.Authorization!.ToString());
            Assert.False(request.Headers.Contains("Cookie"));
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Lease(), options: WorkerProtocol.JsonOptions) };
            }
            Assert.Equal("token", Assert.Single(request.Headers.GetValues("X-Guard-Lease-Token")));
            var page = await request.Content!.ReadFromJsonAsync<GuardRosterPage>(WorkerProtocol.JsonOptions, ct);
            Assert.Equal("Complete", page!.Status);
            return new(++completions == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
        }));
        using var reader = new GuardRosterReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            platformCalls++;
            Assert.Equal("api.live.bilibili.com", request.RequestUri!.Host);
            Assert.Contains("roomid=100", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("ruid=7", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("typ=1", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.False(request.Headers.Contains("X-Worker-Id"));
            Assert.False(request.Headers.Contains("X-Guard-Lease-Token"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"code":0,"data":{"info":{"num":0,"page":0,"now":1},"top3":[],"list":[]}}""")
            });
        }));
        Assert.NotNull(await new GuardRosterSampling(transport, reader).RunOnceAsync(default));
        Assert.Equal(1, platformCalls);
        Assert.Equal(2, completions);
    }

    [Fact]
    public async Task ReportsPlatformRetryAfterAndRejectsRedirectsAsFailures()
    {
        using var reader = new GuardRosterReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(120));
            return Task.FromResult(response);
        }));
        var result = await reader.ReadAsync(Lease(), default);
        Assert.Equal("RateLimited", result.Status);
        Assert.Equal(120, result.RetryAfterSeconds);
        Assert.Empty(result.Members);
        using var redirects = new GuardRosterReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect))));
        Assert.Equal("Failed", (await redirects.ReadAsync(Lease(), default)).Status);
    }

    private static async Task<GuardRosterPage> ReadPageAsync(string body)
    {
        using var reader = new GuardRosterReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) })));

        return await reader.ReadAsync(Lease(), default);
    }

    private static GuardRosterAssignment Lease() => new("snapshot", 100, "7", 1, "token", DateTime.UtcNow.AddMinutes(2), 0.1);
}
