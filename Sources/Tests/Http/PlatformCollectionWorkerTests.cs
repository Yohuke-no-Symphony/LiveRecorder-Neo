using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证主站公开指标采样的字段口径、WBI 请求限频、凭据边界与幂等结果回传。</summary>
public sealed class PlatformCollectionWorkerTests
{
    private const string OWNER = "9007199254740993";
    private const string BVID = "BV17x411w7KC";
    private const string NAV = """{"code":-101,"data":{"wbi_img":{"img_url":"https://i0.hdslb.com/bfs/wbi/7cd084941338484aae1ad9425b84077c.png","sub_url":"https://i0.hdslb.com/bfs/wbi/4932caff0ff746eab6f01bf08b70ac45.png"}}}""";
    private const string DIRECTORY = """
        {"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":[
          {"aid":170001,"bvid":"BV17x411w7KC","mid":9007199254740993,"title":"公开视频", "created":1730000000,
           "pic":"//i0.hdslb.com/cover.jpg","length":"01:02"}]}}}
        """;

    [Fact]
    public async Task ReadsExactFollowerZeroAndKeepsUidAsString()
    {
        var result = await ReadFixtureAsync(Lease(PlatformCollectionAssignment.FOLLOWERS),
            """{"code":0,"data":{"card":{"mid":"9007199254740993"},"follower":0}}""");
        Assert.Equal("Complete", result.Status);
        Assert.Equal(0, result.FollowerCount);
        Assert.Null(result.Directory);
        Assert.Null(result.Video);
    }

    [Fact]
    public async Task ParsesDirectoryMetadataAndPreservesPositiveLargeAuthorUid()
    {
        var result = await ReadFixtureAsync(Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY), DIRECTORY);
        Assert.Equal("Complete", result.Status);
        var page = Assert.IsType<PlatformVideoDirectory>(result.Directory);
        var video = Assert.Single(page.Videos);
        Assert.Equal(OWNER, video.StreamerUid);
        Assert.Equal("170001", video.Aid);
        Assert.Equal(BVID, video.Bvid);
        Assert.Equal(62, video.DurationSeconds);
        Assert.Equal("https://i0.hdslb.com/cover.jpg", video.CoverUrl);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1730000000).UtcDateTime, video.PublishedAtUtc);
    }

    [Fact]
    public async Task KeepsJointSubmissionsInTheCollaboratingStreamersDirectory()
    {
        var assignment = Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY) with { Page = 2 };
        var result = await ReadFixtureAsync(assignment, """
            {"code":0,"data":{"page":{"pn":2,"ps":30,"count":31},"list":{"vlist":[
              {"aid":170001,"bvid":"BV17x411w7KC","mid":7,"is_union_video":1,"title":"联合投稿","created":1730000000}]}}}
            """);

        Assert.Equal("Complete", result.Status);
        var page = Assert.IsType<PlatformVideoDirectory>(result.Directory);
        Assert.Equal(2, page.Page);
        Assert.Equal(31, page.TotalCount);
        var video = Assert.Single(page.Videos);
        Assert.Equal(OWNER, video.StreamerUid);
        Assert.Equal(BVID, video.Bvid);
        Assert.Equal("170001", video.Aid);
    }

    [Fact]
    public async Task AcceptsAnExplicitlyEmptyDirectoryWithANullVideoList()
    {
        var result = await ReadFixtureAsync(Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY),
            """{"code":0,"data":{"page":{"pn":1,"ps":30,"count":0},"list":{"vlist":null}}}""");
        Assert.Equal("Complete", result.Status);
        var page = Assert.IsType<PlatformVideoDirectory>(result.Directory);
        Assert.Equal(0, page.TotalCount);
        Assert.Empty(page.Videos);
    }

    [Fact]
    public async Task SeparatesCoinCountFromLikesAndFavoritesAndRetainsUnknownCounters()
    {
        var result = await ReadFixtureAsync(Lease(PlatformCollectionAssignment.VIDEO_STATISTICS), """
            {"code":0,"data":{"aid":170001,"bvid":"BV17x411w7KC","owner":{"mid":9007199254740993},
              "stat":{"view":"--","like":0,"coin":2,"favorite":3,"reply":null}}}
            """);
        Assert.Equal("Complete", result.Status);
        var video = Assert.IsType<PlatformVideoStatistics>(result.Video);
        Assert.Null(video.ViewCount);
        Assert.Equal(0, video.LikeCount);
        Assert.Equal(2, video.CoinCount);
        Assert.Equal(3, video.FavoriteCount);
        Assert.Null(video.CommentCount);
    }

    [Fact]
    public async Task ReadsStatisticsWhenTheStreamerIsListedAsACollaborator()
    {
        var result = await ReadFixtureAsync(Lease(PlatformCollectionAssignment.VIDEO_STATISTICS), """
            {"code":0,"data":{"aid":170001,"bvid":"BV17x411w7KC","owner":{"mid":7},
              "staff":[{"mid":7},{"mid":9007199254740993}],"stat":{"view":42,"like":11,"coin":7,"favorite":5,"reply":13}}}
            """);

        Assert.Equal("Complete", result.Status);
        Assert.Equal(new PlatformVideoStatistics(BVID, "170001", OWNER, 42, 11, 7, 5, 13), result.Video);
    }

    [Theory]
    [InlineData("Followers", """{"code":0,"data":{"card":{"mid":7},"follower":10}}""", "Failed", "InvalidResponse")]
    [InlineData("Followers", """{"code":0,"data":{"card":{"mid":9007199254740993}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":[]}}}""", "Failed", "IncompleteDirectory")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"page":{"pn":2,"ps":30,"count":0},"list":{"vlist":[]}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":null}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"page":{"pn":1,"ps":30,"count":0},"list":{}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":[{"aid":170001,"bvid":"BV17x411w7KC","mid":7,"is_union_video":0,"title":"别人的投稿","created":1730000000}]}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":[{"aid":170001,"bvid":"BV17x411w7KC","mid":0,"is_union_video":1,"title":"联合投稿","created":1730000000}]}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"is_risk":true,"page":{"pn":1,"ps":30,"count":0},"list":{"vlist":null}}}""", "RateLimited", "PlatformCooldown")]
    [InlineData("VideoDirectory", """{"code":0,"data":{"v_voucher":"private-platform-challenge"}}""", "RateLimited", "PlatformCooldown")]
    [InlineData("VideoDirectory", """{"code":-101}""", "Failed", "AccountUnavailable")]
    [InlineData("VideoDirectory", """{"code":-400,"message":"private-platform-detail"}""", "Failed", "ApiError")]
    [InlineData("VideoDirectory", """{"code":-352,"message":"private-platform-detail"}""", "RateLimited", "PlatformCooldown")]
    [InlineData("VideoStatistics", """{"code":-404}""", "Unavailable", "VideoUnavailable")]
    [InlineData("VideoStatistics", """{"code":62002}""", "Unavailable", "VideoUnavailable")]
    [InlineData("VideoStatistics", """{"code":0,"data":{"aid":170001,"bvid":"BV17x411w7KC","owner":{"mid":7},"stat":{"view":1}}}""", "Failed", "InvalidResponse")]
    [InlineData("VideoStatistics", """{"code":0,"data":{"aid":170001,"bvid":"BV17x411w7KC","owner":{"mid":7},"staff":[{"mid":7},{"mid":8}],"stat":{"view":1}}}""", "Failed", "InvalidResponse")]
    public async Task RejectsMissingAndCrossScopeDataWithoutInventingZerosOrDeletedState(string kind, string json, string status, string error)
    {
        var result = await ReadFixtureAsync(Lease(kind), json);
        Assert.Equal(status, result.Status);
        Assert.Equal(error, result.Error);
        Assert.Null(result.FollowerCount);
        Assert.Null(result.Directory);
        Assert.Null(result.Video);
    }

    [Fact]
    public async Task ReusesWbiSignerAndSeparatesNavFromCookieBoundDirectoryRequestByInterval()
    {
        var calls = new List<(string Path, long Started)>();
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            calls.Add((request.RequestUri!.AbsolutePath, Stopwatch.GetTimestamp()));
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("X-Worker-Id"));
            Assert.False(request.Headers.Contains("X-Platform-Lease-Token"));
            if (request.RequestUri.AbsolutePath.EndsWith("/nav", StringComparison.Ordinal))
            {
                Assert.False(request.Headers.Contains("Cookie"));
                return Task.FromResult(Json(NAV));
            }
            Assert.Equal("/x/space/wbi/arc/search", request.RequestUri.AbsolutePath);
            Assert.Contains("SESSDATA=platform-session", Assert.Single(request.Headers.GetValues("Cookie")), StringComparison.Ordinal);
            Assert.Contains("w_rid=", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("wts=", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("order=pubdate", request.RequestUri.Query, StringComparison.Ordinal);
            return Task.FromResult(Json(DIRECTORY));
        }));
        var lease = Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY);
        Assert.Equal("Complete", (await reader.ReadAsync(lease, new("123", "SESSDATA=platform-session"), default)).Status);
        Assert.Equal(2, calls.Count);
        Assert.True(Stopwatch.GetElapsedTime(calls[0].Started, calls[1].Started) >= TimeSpan.FromMilliseconds(90));
        Assert.Equal("Complete", (await reader.ReadAsync(lease, new("123", "SESSDATA=platform-session"), default)).Status);
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task ReportsSignerRateLimitWithRetryAfterBeforeAnyDirectoryFetch()
    {
        var calls = 0;
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            calls++;
            Assert.EndsWith("/nav", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            var response = new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(180));
            return Task.FromResult(response);
        }));
        var result = await reader.ReadAsync(Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY), new("123", "cookie"), default);
        Assert.Equal("RateLimited", result.Status);
        Assert.Equal(180, result.RetryAfterSeconds);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task PreservesRetryAfterOnAPlatformRateLimitInsideAnHttpSuccess()
    {
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
        {
            var response = Json("""{"code":-429,"message":"limited"}""");
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(120));
            return Task.FromResult(response);
        }));

        var result = await reader.ReadAsync(Lease(PlatformCollectionAssignment.FOLLOWERS), null, default);
        Assert.Equal("RateLimited", result.Status);
        Assert.Equal(120, result.RetryAfterSeconds);
    }

    [Fact]
    public async Task ParallelSamplersShareTheRequestIntervalAfterAnHttpFailure()
    {
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "secret" };
        var tokens = new List<string>();
        using var permits = new PlatformCollectionPermitTransport(options, new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/worker/analytics/collection/request-permit", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer secret", request.Headers.Authorization!.ToString());
            Assert.Equal("worker", Assert.Single(request.Headers.GetValues("X-Worker-Id")));
            tokens.Add(Assert.Single(request.Headers.GetValues("X-Collection-Lease-Token")));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        var gate = new PlatformCollectionRequestGate(permits, TimeProvider.System);
        var firstRequestAt = 0L;
        using var platform = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
        {
            firstRequestAt = Stopwatch.GetTimestamp();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }), gate);
        using var guards = new GuardRosterReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            Assert.True(Stopwatch.GetElapsedTime(firstRequestAt) >= TimeSpan.FromMilliseconds(90));
            Assert.False(request.Headers.Contains("X-Collection-Lease-Token"));
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(Json("""{"code":0,"data":{"info":{"num":0,"page":0,"now":1},"top3":[],"list":[]}}"""));
        }), gate);

        var first = Lease(PlatformCollectionAssignment.FOLLOWERS) with { RequiresRequestPermit = true };
        var second = new GuardRosterAssignment("snapshot", 100, "7", 1, "guard-token", DateTime.UtcNow.AddMinutes(2), 0.1,
            RequiresRequestPermit: true);
        Assert.Equal("Failed", (await platform.ReadAsync(first, null, default)).Status);
        Assert.Equal("Complete", (await guards.ReadAsync(second, default)).Status);
        Assert.Equal(["token", "guard-token"], tokens);
    }

    [Fact]
    public async Task ParallelDirectoryStopsWithoutCompletingWhenCooldownStartsBetweenSigningAndFetching()
    {
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "secret" };
        var lease = Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY) with { RequiresRequestPermit = true };
        var permitRequests = 0;
        var platformRequests = 0;
        var completions = 0;
        using var permits = new PlatformCollectionPermitTransport(options, new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(new HttpResponseMessage(++permitRequests == 1 ? HttpStatusCode.NoContent : HttpStatusCode.TooManyRequests))));
        using var transport = new PlatformCollectionTransport(options, new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = JsonContent.Create(lease, options: WorkerProtocol.JsonOptions) });
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/credentials", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = JsonContent.Create(new AudienceMedalCredentials("123", "cookie"), options: WorkerProtocol.JsonOptions) });
            }
            completions++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            platformRequests++;
            Assert.EndsWith("/nav", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(Json(NAV));
        }), new(permits, TimeProvider.System));

        await Assert.ThrowsAsync<PlatformCollectionPermitException>(() => new PlatformCollectionSampling(transport, reader).RunOnceAsync(default));
        Assert.Equal(2, permitRequests);
        Assert.Equal(1, platformRequests);
        Assert.Equal(0, completions);
    }

    [Theory]
    [InlineData("""{"code":-400,"message":"private-platform-detail"}""", "-400", "ApiError")]
    [InlineData("""{"code":0,"data":null,"message":"private-platform-detail"}""", "0", "InvalidResponse", "data")]
    [InlineData("""{"code":0,"data":{"page":{"pn":1,"ps":"private-platform-detail","count":1}}}""", "0", "InvalidResponse", "data.page.ps")]
    [InlineData("""{"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":"private-platform-detail"}}}""", "0", "InvalidResponse", "data.list.vlist")]
    [InlineData("""{"code":0,"data":{"page":{"pn":1,"ps":30,"count":1},"list":{"vlist":[{"aid":170001,"bvid":"BV17x411w7KC","mid":"private-platform-detail"}]}}}""", "0", "InvalidResponse", "data.list.vlist[0].mid")]
    public async Task ReportsTheDirectoryApiCodeAndInvalidFieldWithoutLoggingCredentialsOrResponseText(string body,
        string code, string error, string? field = null)
    {
        var diagnostics = new List<string>();
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
            Task.FromResult(Json(request.RequestUri!.AbsolutePath.EndsWith("/nav", StringComparison.Ordinal) ? NAV : body))));

        var result = await reader.ReadAsync(Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY), new("123", "SESSDATA=platform-session"),
            default, diagnostics.Add);

        Assert.Equal(error, result.Error);
        var line = Assert.Single(diagnostics);
        var fieldDetail = field is null ? "" : $" (field: {field})";
        Assert.Equal($"Platform collection (VideoDirectory, data response): API code {code}, {error}{fieldDetail}.", line);
        Assert.DoesNotContain("private-platform-detail", line);
        Assert.DoesNotContain("platform-session", line);
    }

    [Theory]
    [InlineData("""{"code":0,"data":{"page":{"num":2,"size":10,"count":11}}}""", "reason=Missing")]
    [InlineData("""{"code":0,"data":{"page":{"num":2,"size":10,"count":11},"replies":"private-platform-detail"}}""", "reason=UnexpectedType, replies=String")]
    [InlineData("""{"code":0,"data":{"page":{"num":2,"size":10,"count":11},"replies":[]}}""", "reason=EmptyWithReportedCount, replies=Array, reportedCount=11")]
    [InlineData("""{"code":0,"data":{"page":{"num":2,"size":10,"count":11},"replies":null}}""", "reason=EmptyWithReportedCount, replies=Null, reportedCount=11")]
    public async Task ReportsWhyAReplyPageFailedWithoutLoggingCredentialsOrResponseText(string body, string detail)
    {
        var diagnostics = new List<string>();
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            Assert.Equal("/x/v2/reply/reply", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(body));
        }));

        var result = await reader.ReadAsync(ReplyLease(), new("123", "SESSDATA=platform-session"),
            default, diagnostics.Add);

        Assert.Equal("Failed", result.Status);
        Assert.Equal("InvalidResponse", result.Error);
        Assert.Null(result.Comments);
        var line = Assert.Single(diagnostics);
        Assert.Equal($"Platform collection (VideoReplies, data response): API code 0, InvalidResponse (field: data.replies) (bvid={BVID}, rootRpid=12345, page=2, pageSize=10, {detail}).", line);
        Assert.DoesNotContain("private-platform-detail", line);
        Assert.DoesNotContain("platform-session", line);
    }

    [Theory]
    [InlineData("""{"code":0,"data":{"page":{"num":2,"size":10,"count":10},"replies":[]}}""")]
    [InlineData("""{"code":0,"data":{"page":{"num":2,"size":10,"count":10},"replies":null}}""")]
    public async Task AcceptsAnEmptyReplyPageBeyondTheReportedCount(string body)
    {
        var diagnostics = new List<string>();
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(Json(body))));

        var result = await reader.ReadAsync(ReplyLease(), new("123", "SESSDATA=platform-session"),
            default, diagnostics.Add);

        Assert.Equal("Complete", result.Status);
        var page = Assert.IsType<PlatformCommentPage>(result.Comments);
        Assert.Equal(2, page.Page);
        Assert.Empty(page.Items);
        Assert.False(page.HasMore);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task DirectoryCredentialsAreRetrievedByLeaseAndNeverForwardedToCoordinatorResults()
    {
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "key" };
        var completions = 0;
        var credentials = 0;
        using var transport = new PlatformCollectionTransport(options, new AiWorkerTestHttpHandler(respond: async (request, ct) =>
        {
            Assert.False(request.Headers.Contains("Cookie"));
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY), options: WorkerProtocol.JsonOptions) };
            }
            Assert.Equal("token", Assert.Single(request.Headers.GetValues("X-Platform-Lease-Token")));
            if (request.Method == HttpMethod.Get)
            {
                credentials++;
                Assert.EndsWith("/job/credentials", request.RequestUri.AbsolutePath, StringComparison.Ordinal);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new AudienceMedalCredentials("123", "SESSDATA=platform-session")) };
            }
            completions++;
            var json = await request.Content!.ReadAsStringAsync(ct);
            Assert.DoesNotContain("platform-session", json, StringComparison.Ordinal);
            Assert.DoesNotContain("cookie", json, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Complete", JsonSerializer.Deserialize<PlatformCollectionResult>(json, WorkerProtocol.JsonOptions)!.Status);
            return new(HttpStatusCode.NoContent);
        }));
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
            Task.FromResult(Json(request.RequestUri!.AbsolutePath.EndsWith("/nav", StringComparison.Ordinal) ? NAV : DIRECTORY))));
        Assert.NotNull(await new PlatformCollectionSampling(transport, reader).RunOnceAsync(default));
        Assert.Equal(1, credentials);
        Assert.Equal(1, completions);
    }

    [Theory]
    [InlineData("VideoDirectory", true, true, "Running")]
    [InlineData("VideoComments", true, true, "Running")]
    [InlineData("VideoReplies", true, true, "Running")]
    [InlineData("VideoComments", true, false, "Complete")]
    [InlineData("VideoReplies", false, true, "Complete")]
    public async Task ReportsPageProgressWithoutWaiting(string kind, bool acceptsProgress, bool hasMore, string expected)
    {
        var lease = Lease(kind) with { AcceptsPageProgress = acceptsProgress };
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "key" };
        PlatformCollectionResult? report = null;
        using var transport = new PlatformCollectionTransport(options, new AiWorkerTestHttpHandler(respond: async (request, ct) =>
        {
            report = await request.Content!.ReadFromJsonAsync<PlatformCollectionResult>(WorkerProtocol.JsonOptions, ct);
            return new(HttpStatusCode.NoContent);
        }));
        var page = kind == PlatformCollectionAssignment.VIDEO_DIRECTORY
            ? new PlatformCollectionResult("Complete", kind, DateTime.UtcNow, Directory: new(1, 30, hasMore ? 31 : 30, []))
            : new PlatformCollectionResult("Complete", kind, DateTime.UtcNow, Comments: new("1", lease.RootRpid, 1, 10, hasMore, []));
        await transport.CompleteAsync(lease, page, default);
        Assert.Equal(expected, report?.Status);
    }

    [Fact]
    public async Task ReturnsBoundedFailureWhenRequiredRequestSpacingCannotFitTheLease()
    {
        var calls = 0;
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
        {
            calls++;
            return Task.FromResult(Json(NAV));
        }));
        var lease = Lease(PlatformCollectionAssignment.VIDEO_DIRECTORY) with
        {
            RequestIntervalSeconds = 3600,
            LeaseUntilUtc = DateTime.UtcNow.AddSeconds(10)
        };
        var result = await reader.ReadAsync(lease, new("123", "cookie"), default);
        Assert.Equal("Failed", result.Status);
        Assert.Equal("RequestIntervalExceedsLease", result.Error);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("Followers")]
    [InlineData("VideoStatistics")]
    public async Task NeverFetchesOrSendsCookiesForPublicMetricsAndRetriesOnlyTheResult(string kind)
    {
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "key" };
        var completions = 0;
        var platformCalls = 0;
        using var transport = new PlatformCollectionTransport(options, new AiWorkerTestHttpHandler(respond: async (request, ct) =>
        {
            Assert.Equal("Bearer key", request.Headers.Authorization!.ToString());
            Assert.False(request.Headers.Contains("Cookie"));
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Lease(kind), options: WorkerProtocol.JsonOptions) };
            }
            Assert.EndsWith("/job/complete", request.RequestUri.AbsolutePath, StringComparison.Ordinal);
            Assert.Equal("token", Assert.Single(request.Headers.GetValues("X-Platform-Lease-Token")));
            var result = await request.Content!.ReadFromJsonAsync<PlatformCollectionResult>(WorkerProtocol.JsonOptions, ct);
            Assert.Equal("Complete", result!.Status);
            Assert.Equal(kind, result.Kind);
            return new(++completions == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
        }));
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            platformCalls++;
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(Json(kind == PlatformCollectionAssignment.FOLLOWERS
                ? """{"code":0,"data":{"card":{"mid":9007199254740993},"follower":10}}"""
                : """{"code":0,"data":{"aid":170001,"bvid":"BV17x411w7KC","owner":{"mid":9007199254740993},"stat":{"view":10}}}"""));
        }));
        Assert.NotNull(await new PlatformCollectionSampling(transport, reader).RunOnceAsync(default));
        Assert.Equal(1, platformCalls);
        Assert.Equal(2, completions);
    }

    [Fact]
    public async Task RotatesAllSamplingQueuesWhileEveryQueueHasWork()
    {
        var options = new WorkerConnectionOptions { ApiBaseUrl = "https://coordinator.example", WorkerId = "worker", Secret = "key" };
        var claimed = new List<string>();
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        HttpMessageHandler Coordinator(string kind) => new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                claimed.Add(kind);
                if (claimed.Count == 6)
                {
                    observed.TrySetResult();
                }
                object lease = kind switch
                {
                    "Medal" => new AudienceMedalAssignment("medal", OWNER, "token", DateTime.UtcNow.AddMinutes(2)),
                    "Guard" => new GuardRosterAssignment("guard", 100, OWNER, 1, "token", DateTime.UtcNow.AddMinutes(2), 0.1),
                    _ => Lease(PlatformCollectionAssignment.FOLLOWERS)
                };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(lease, lease.GetType(), options: WorkerProtocol.JsonOptions)
                });
            }
            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new AudienceMedalCredentials("123", "cookie") { RequestIntervalSeconds = 0.1 })
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        using var medalTransport = new AudienceMedalWorkerTransport(options, Coordinator("Medal"));
        using var wall = new AudienceMedalWallReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(Json("""{"code":0,"data":{"close_space_medal":1}}"""))));
        using var guardTransport = new GuardRosterWorkerTransport(options, Coordinator("Guard"));
        using var roster = new GuardRosterReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(Json("""{"code":0,"data":{"info":{"num":0,"page":1,"now":1},"top3":[],"list":[]}}"""))));
        using var platformTransport = new PlatformCollectionTransport(options, Coordinator("Platform"));
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (_, _) =>
            Task.FromResult(Json("""{"code":0,"data":{"card":{"mid":9007199254740993},"follower":10}}"""))));
        using var transport = new AnalyticsExecutionTransport(options);
        using var workspace = new AnalyticsWorkspace("platform-rotation-test", _ => { });
        var runtime = new AnalyticsWorkerRuntime(_ => { }, new(), workspace, transport, new(medalTransport, wall),
            new(guardTransport, roster), new(platformTransport, reader));
        using var stopping = new CancellationTokenSource();
        var heartbeat = runtime.WaitForNextHeartbeatAsync(TimeSpan.FromMinutes(1), stopping.Token);
        try
        {
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(new[] { "Medal", "Guard", "Platform", "Medal", "Guard", "Platform" }, claimed.Take(6));
            Assert.False(heartbeat.IsCompleted);
        }
        finally
        {
            await stopping.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
            await runtime.StopAsync();
        }
    }

    private static async Task<PlatformCollectionResult> ReadFixtureAsync(PlatformCollectionAssignment assignment, string body)
    {
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
            Task.FromResult(Json(request.RequestUri!.AbsolutePath == "/x/web-interface/nav" ? NAV : body))));
        var credentials = assignment.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY
            ? new AudienceMedalCredentials("123", "SESSDATA=fixture")
            : null;

        return await reader.ReadAsync(assignment, credentials, default);
    }

    private static PlatformCollectionAssignment Lease(string kind) =>
        new("job", kind, OWNER, "token", DateTime.UtcNow.AddMinutes(2), 0.1, Bvid: kind == PlatformCollectionAssignment.VIDEO_STATISTICS ? BVID : null);

    private static PlatformCollectionAssignment ReplyLease() => Lease(PlatformCollectionAssignment.VIDEO_REPLIES) with
    {
        Page = 2, PageSize = PlatformCollectionAssignment.COMMENT_PAGE_SIZE, Bvid = BVID, Aid = "170001", RootRpid = "12345"
    };

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
}
