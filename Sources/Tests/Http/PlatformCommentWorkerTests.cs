using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;
using Yohuke.DanmuCore.Apis;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using static Yohuke.LiveRecorder.Analytics.Contracts.PlatformCollectionAssignment;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证投稿评论请求、游标续页、楼层来源和不可见状态。</summary>
public sealed class PlatformCommentWorkerTests
{
    private const string ROOT = "9007199254740993";
    private const string OFFSET = """{"direction":1,"data":{"cursor":"评论+3/4"}}""";
    private const string NAV = """{"code":0,"data":{"wbi_img":{"img_url":"https://i0.hdslb.com/bfs/wbi/7cd084941338484aae1ad9425b84077c.png","sub_url":"https://i0.hdslb.com/bfs/wbi/4932caff0ff746eab6f01bf08b70ac45.png"}}}""";

    [Fact]
    public async Task DeduplicatesPinnedRootAndReturnsOpaqueContinuationWithoutInliningPreviewReplies()
    {
        var first = Row(ROOT, "0", "0");
        var reply = new
        {
            code = 0, data = new
            {
                cursor = new { is_end = false, next = 2, pagination_reply = new { next_offset = OFFSET } },
                replies = new[] { first }, top = new { upper = first, admin = Row("201", "0", "0") }
            }
        };
        var result = await ReadFixtureAsync(Lease(VIDEO_COMMENTS), JsonSerializer.Serialize(reply));
        var page = Assert.IsType<PlatformCommentPage>(result.Comments);
        Assert.True(page.HasMore);
        Assert.Equal("offset:" + OFFSET, page.NextCursor);
        Assert.Equal([ROOT, "201"], page.Items.Select(item => item.Rpid));
        var root = page.Items[0];
        Assert.Equal("9007199254740995", root.Uid);
        Assert.Null(root.RootRpid);
        Assert.Null(root.ParentRpid);
        Assert.Null(root.Likes);
        Assert.Equal(11, root.ReplyCount);
        Assert.Equal("一条评论", root.Text);
        Assert.Null(root.Emoticons);
    }

    [Fact]
    public async Task BindsNestedReplyToVideoRootAndItsActualParentOnLastPage()
    {
        var response = new
        {
            code = 0, data = new { page = new { num = 2, size = 10, count = 11 }, root = new { oid = 170001, rpid = ROOT },
                replies = new[] { Row("301", ROOT, "300") } }
        };
        var lease = Lease(VIDEO_REPLIES) with { Page = 2, AcceptsPartialReplyPages = true };
        var body = JsonSerializer.Serialize(response);
        var result = await ReadFixtureAsync(lease, body);
        var page = Assert.IsType<PlatformCommentPage>(result.Comments);
        Assert.False(page.HasMore);
        Assert.False(page.HasSkippedReplies);
        Assert.Null(page.NextCursor);
        var item = Assert.Single(page.Items);
        Assert.Equal(ROOT, item.RootRpid);
        Assert.Equal("300", item.ParentRpid);
        Assert.Equal(DateTimeKind.Utc, item.PublishedAtUtc.Kind);
        var mismatched = await ReadFixtureAsync(lease with { RootRpid = "100" }, body);
        Assert.Equal("Failed", mismatched.Status);
        Assert.Equal("InvalidResponse", mismatched.Error);
        Assert.Null(mismatched.Comments);
        var wrongPage = await ReadFixtureAsync(lease with { Page = 1 }, body);
        Assert.Equal("Failed", wrongPage.Status);
        Assert.Equal("InvalidResponse", wrongPage.Error);
        Assert.Null(wrongPage.Comments);
    }

    [Fact]
    public async Task PreservesReadableRepliesAroundInvalidItemsOnlyWhenTheLeaseAcceptsPartialPages()
    {
        var response = new
        {
            code = 0,
            data = new
            {
                page = new { num = 1, size = 10, count = 4 },
                replies = new[]
                {
                    Row("301", ROOT, ROOT), Row("302", "100", "100"),
                    Row("303", ROOT, ROOT, new { message = new string('x', 4097) }), Row("304", ROOT, "301")
                }
            }
        };
        var body = JsonSerializer.Serialize(response);
        var lease = Lease(VIDEO_REPLIES);
        var result = await ReadFixtureAsync(lease with { AcceptsPartialReplyPages = true }, body);
        Assert.Equal("Complete", result.Status);
        var page = Assert.IsType<PlatformCommentPage>(result.Comments);
        Assert.True(page.HasSkippedReplies);
        Assert.False(page.HasMore);
        Assert.Equal(["301", "304"], page.Items.Select(item => item.Rpid));

        var legacy = await ReadFixtureAsync(lease, body);
        Assert.Equal("Unavailable", legacy.Status);
        Assert.Equal("VisibilityUnavailable", legacy.Error);
        Assert.Null(legacy.Comments);
    }

    [Theory]
    [InlineData(1, 1, true, false)]
    [InlineData(2, 21, true, true)]
    [InlineData(2, 21, false, true)]
    [InlineData(2, 11, false, false)]
    public async Task MarksEmptyReplyPagesInsideTheReportedCountAndUsesTheCountForContinuation(
        int pageNumber, int count, bool emptyArray, bool hasMore)
    {
        var body = JsonSerializer.Serialize(new
        {
            code = 0,
            data = new { page = new { num = pageNumber, size = 10, count }, replies = emptyArray ? Array.Empty<object>() : null }
        });
        var lease = Lease(VIDEO_REPLIES) with { Page = pageNumber, AcceptsPartialReplyPages = true };
        var result = await ReadFixtureAsync(lease, body);
        Assert.Equal("Complete", result.Status);
        var page = Assert.IsType<PlatformCommentPage>(result.Comments);
        Assert.Equal(pageNumber, page.Page);
        Assert.Equal(ROOT, page.RootRpid);
        Assert.Empty(page.Items);
        Assert.True(page.HasSkippedReplies);
        Assert.Equal(hasMore, page.HasMore);
    }

    [Theory]
    [InlineData(VIDEO_COMMENTS)]
    [InlineData(VIDEO_REPLIES)]
    public async Task KeepsOnlyEmoticonsWithPlatformImagesAndMarkersInTheComment(string kind)
    {
        const string MESSAGE = "你好[打call][UP_42_加油][打call][外站][异常端口][凭据][损坏映射]";
        const string CREATOR_MARKER = "[UP_42_加油]";
        var root = kind == VIDEO_REPLIES ? ROOT : "0";
        var emote = new Dictionary<string, object>
        {
            ["[打call]"] = new { url = "http://i0.hdslb.com/bfs/emote/wave.png" },
            [CREATOR_MARKER] = new { url = "//i1.hdslb.com/bfs/emote/creator.png" },
            ["[未出现]"] = new { url = "https://i0.hdslb.com/bfs/emote/unused.png" },
            ["[外站]"] = new { url = "https://i0.hdslb.com.example.test/emote.png" },
            ["[异常端口]"] = new { url = "https://i0.hdslb.com:444/emote.png" },
            ["[凭据]"] = new { url = "https://user@i0.hdslb.com/emote.png" },
            ["[损坏映射]"] = "unexpected",
            ["你好"] = new { url = "https://i0.hdslb.com/emote.png" }
        };
        var response = new
        {
            code = 0,
            data = new
            {
                cursor = new { is_end = true }, page = new { num = 1, size = 10, count = 2 },
                replies = new[]
                {
                    Row("301", root, root, new { message = MESSAGE, emote }),
                    Row("302", root, root, new { message = "无表情", emote = new { } })
                }
            }
        };

        var result = await ReadFixtureAsync(Lease(kind), JsonSerializer.Serialize(response));

        var page = Assert.IsType<PlatformCommentPage>(result.Comments);
        Assert.Equal(MESSAGE, page.Items[0].Text);
        Assert.Equal(new PlatformCommentEmoticon[]
        {
            new(CREATOR_MARKER, "https://i1.hdslb.com/bfs/emote/creator.png"),
            new("[打call]", "https://i0.hdslb.com/bfs/emote/wave.png")
        }, page.Items[0].Emoticons);
        Assert.Empty(page.Items[1].Emoticons!);
    }

    [Theory]
    [InlineData(VIDEO_COMMENTS, """{"code":0,"data":{"cursor":{"is_end":true},"replies":null}}""", "Complete", null)]
    [InlineData(VIDEO_COMMENTS, """{"code":0,"data":{"cursor":{"is_end":true,"all_count":2},"replies":null}}""", "Unavailable", "VisibilityUnavailable")]
    [InlineData(VIDEO_COMMENTS, """{"code":0,"data":{"page":{"num":0,"size":0,"count":0},"replies":null}}""", "Failed", "InvalidResponse")]
    [InlineData(VIDEO_COMMENTS, """{"code":0,"data":{"cursor":{"is_end":false,"next":2},"replies":null}}""", "Failed", "InvalidResponse")]
    [InlineData(VIDEO_REPLIES, """{"code":0,"data":{"page":{"num":1,"size":10,"count":3},"replies":null}}""", "Unavailable", "VisibilityUnavailable")]
    [InlineData(VIDEO_REPLIES, """{"code":0,"data":{"page":{"num":1,"size":10,"count":1},"replies":[]}}""", "Unavailable", "VisibilityUnavailable")]
    [InlineData(VIDEO_REPLIES, """{"code":0,"data":{"page":{"num":1,"size":10,"count":0},"replies":[]}}""", "Complete", null)]
    [InlineData(VIDEO_REPLIES, """{"code":12002,"message":"评论区已关闭"}""", "Unavailable", "CommentsClosed")]
    [InlineData(VIDEO_COMMENTS, """{"code":-403}""", "Unavailable", "VisibilityUnavailable")]
    [InlineData(VIDEO_COMMENTS, """{"code":-352}""", "RateLimited", "PlatformCooldown")]
    [InlineData(VIDEO_COMMENTS, """{"code":0,"data":{"v_voucher":"challenge"}}""", "RateLimited", "PlatformCooldown")]
    public async Task DistinguishesVerifiedEmptyPagesFromUnavailableOrIncompleteSource(string kind, string body, string status, string? error)
    {
        var result = await ReadFixtureAsync(Lease(kind), body);
        Assert.Equal(status, result.Status);
        Assert.Equal(error, result.Error);
        if (status == "Complete")
        {
            Assert.Empty(result.Comments!.Items);
            Assert.False(result.Comments.HasMore);
        }
        else
        {
            Assert.Null(result.Comments);
        }
    }

    [Theory]
    [InlineData(VIDEO_COMMENTS)]
    [InlineData(VIDEO_REPLIES)]
    public async Task RequestsAssignedCommentPageWithScopedCookieAndHonorsPlatformCooldown(string kind)
    {
        var calls = 0;
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/nav", StringComparison.Ordinal))
            {
                Assert.False(request.Headers.Contains("Cookie"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(NAV) });
            }
            calls++;
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("170001", query["oid"].ToString());
            Assert.Equal("1", query["type"].ToString());
            Assert.Contains("SESSDATA=fixture", Assert.Single(request.Headers.GetValues("Cookie")));
            if (kind == VIDEO_COMMENTS)
            {
                Assert.Equal("/x/v2/reply/wbi/main", uri.AbsolutePath);
                using var pagination = JsonDocument.Parse(query["pagination_str"].ToString());
                Assert.Equal(OFFSET, pagination.RootElement.GetProperty("offset").GetString());
                Assert.Equal("2", query["mode"].ToString());
                var mixin = BilibiliWbiSigner.GetMixinKey("7cd084941338484aae1ad9425b84077c", "4932caff0ff746eab6f01bf08b70ac45");
                var signed = string.Join("&", query.Where(pair => pair.Key != "w_rid").OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value.ToString()))) + mixin;
                Assert.Equal(Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant(), query["w_rid"].ToString());
            }
            else
            {
                Assert.Equal("/x/v2/reply/reply", uri.AbsolutePath);
                Assert.Equal(ROOT, query["root"].ToString());
                Assert.Equal("2", query["pn"].ToString());
            }
            var limited = new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
            limited.Headers.RetryAfter = new(TimeSpan.FromSeconds(15));
            return Task.FromResult(limited);
        }));
        var lease = Lease(kind) with { Page = 2, CommentCursor = kind == VIDEO_COMMENTS ? "offset:" + OFFSET : null };
        var result = await reader.ReadAsync(lease, new("123", "SESSDATA=fixture"), default);
        Assert.Equal(1, calls);
        Assert.Equal("RateLimited", result.Status);
        Assert.Equal(15, result.RetryAfterSeconds);
    }

    private static async Task<PlatformCollectionResult> ReadFixtureAsync(PlatformCollectionAssignment assignment, string body)
    {
        using var reader = new PlatformCollectionReader(new AiWorkerTestHttpHandler(respond: (request, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath == "/x/web-interface/nav" ? NAV : body)
            })));

        return await reader.ReadAsync(assignment, new("123", "SESSDATA=fixture"), default);
    }

    private static object Row(string rpid, string root, string parent, object? content = null) => new
    {
        rpid, oid = 170001, mid = "9007199254740995", root, parent, ctime = 1730000000, rcount = 11,
        member = new { mid = "9007199254740995", uname = "观众" }, content = content ?? new { message = "一条评论" },
        replies = new[] { new { rpid = 301 } }
    };

    private static PlatformCollectionAssignment Lease(string kind) => new("job", kind, "123", "token", DateTime.UtcNow.AddMinutes(2),
        0.1, PageSize: kind == VIDEO_COMMENTS ? COMMENT_ROOT_PAGE_SIZE : COMMENT_PAGE_SIZE, Bvid: "BV17x411w7KC", Aid: "170001",
        RootRpid: kind == VIDEO_REPLIES ? ROOT : null, DirectoryJobId: "directory");
}
