using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证投稿评论作者检索、回合时点与历史结果的授权。</summary>
public sealed class AgentVideoCommentsHttpTests
{
    [MongoHttpFact]
    public async Task AuthorIndexRepairsPartialWritesAndKeepsAliasesVisibleOnlyFromTheirFirstArchivedComment()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var authors = site.Context.Collection<VideoCommentAuthorAlias>(VideoCommentAuthorAlias.COLLECTION);
        var archive = site.App.Services.GetRequiredService<VideoCommentArchive>();
        var past = DateTime.UtcNow.AddMonths(-1);
        var first = new PlatformCommentItem("11", "9123", "☀️Alpha🌙", "旧评论", past, null, null, null, null);
        var job = new PlatformCollectionJob { StreamerId = "first", Bvid = "BV1xx411c7mD" };
        var page = new PlatformCommentPage("17", null, 1, 20, false, [first, first with { Rpid = "12" }]);
        Assert.Empty((await archive.SearchAuthorsAsync(null, null, null, DateTime.UtcNow, 1, default)).Items);
        await archive.WritePageAsync(job, page, past, default);
        var afterFirst = DateTime.UtcNow;
        await authors.DeleteManyAsync(row => row.Uid == first.Uid);
        await archive.WritePageAsync(job, page, past, default);
        Assert.True(await archive.HasAuthorAsync(first.Uid, first.Name, afterFirst, default));
        Assert.False(await archive.HasAuthorAsync(first.Uid, first.Name, past.AddMinutes(1), default));

        var second = new PlatformCollectionJob { StreamerId = job.StreamerId, Bvid = job.Bvid };
        var later = afterFirst.AddMinutes(1);
        var renamed = first with { Name = "第二署名" };
        await archive.WritePageAsync(second, page with { Items = [renamed] }, later, default);
        await archive.WritePageAsync(job, page, past, default);
        Assert.Equal(2, await authors.CountDocumentsAsync(row => row.StreamerId == job.StreamerId));
        Assert.False(await archive.HasAuthorAsync(first.Uid, renamed.Name, afterFirst, default));
        var alias = await archive.SearchAuthorsAsync(null, "pHa🌙", job.StreamerId, later, 1, default);
        Assert.Equal(first.Name, Assert.Single(alias.Items).Name);
        var uid = await archive.SearchAuthorsAsync(null, "123", job.StreamerId, later, 1, default);
        Assert.Equal(renamed.Name, Assert.Single(uid.Items).Name);
        Assert.Empty((await archive.SearchAuthorsAsync(null, first.Uid, "other", later, 1, default)).Items);
    }

    [MongoHttpFact]
    public async Task CommentOnlyReaderCanFindMentionAndTraceRepliesAtTheTurnTime()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var settings = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://agent.test/v1", Model = "comment-tools", ApiKey = "test-key"
        });
        settings.EnsureSuccessStatusCode();

        var reader = await site.CreateUserAsync("comment-reader@example.test");
        var users = site.Context.Collection<UserAccount>("users");
        Task GrantAsync(params string[] rights) => users.UpdateOneAsync(u => u.Id == reader.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE, ..rights])));
        await GrantAsync(PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE);
        using var member = site.NewBrowser();
        await member.LoginAsync(reader.Email, HttpServerFixture.USER_PASSWORD);

        const string NAME = "同名";
        const string UID = "9007199254740993";
        const string BV = "BV1xx411c7mD";
        const string ROOT = "890000000000000001";
        const string REPLY = "890000000000000002";
        var observed = DateTime.UtcNow.AddDays(-1);
        var archive = site.App.Services.GetRequiredService<VideoCommentArchive>();
        var job = new PlatformCollectionJob { StreamerId = "a", Bvid = BV, VideoTitle = "投稿标题" };
        var root = new PlatformCommentItem(ROOT, "42", NAME, "主评论", observed.AddHours(-2), null, null, 5, 1);
        var reply = new PlatformCommentItem(REPLY, UID, NAME, "原始楼中楼", observed.AddHours(-1), ROOT, ROOT, 3, 0);
        await archive.WritePageAsync(job, new("123", null, 1, 20, false, [root]), observed, default);
        await archive.WritePageAsync(job, new("123", ROOT, 1, 20, false, [reply]), observed, default);

        var tools = site.App.Services.GetRequiredService<AgentDataTools>();
        var candidates = await member.Client.GetFromJsonAsync<JsonObject>("/api/agent/mentions?q=" + Uri.EscapeDataString(NAME));
        Assert.Equal(new[] { "42", UID }, candidates!["items"]!.AsArray().Select(row => row!["id"]!.ToString()).Order());
        var authors = await tools.ReadAsync(reader.Id, "search_audience", new() { ["source"] = "videoComments", ["query"] = NAME },
            DateTime.UtcNow, default);
        Assert.Equal(2, authors["items"]!.AsArray().Count);
        var exact = await tools.ReadAsync(reader.Id, "search_audience", new() { ["source"] = "videoComments", ["uid"] = UID },
            DateTime.UtcNow, default);
        Assert.Equal(UID, Assert.Single(exact["items"]!.AsArray())!["uid"]!.ToString());
        Assert.Equal(403, (await Assert.ThrowsAsync<InfrastructureException>(() =>
            tools.ReadAsync(reader.Id, "search_audience", new() { ["query"] = NAME }, DateTime.UtcNow, default))).StatusCode);
        var mention = await tools.BindAsync(reader.Id, "@同名", [new("user", UID, 0, 3)], default);
        Assert.Empty(mention.SessionIds);
        Assert.Equal(new[] { PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE }.Order(),
            mention.Permissions.Order());
        Assert.Equal(400, (await Assert.ThrowsAsync<InfrastructureException>(() =>
            tools.BindAsync(reader.Id, "@伪造", [new("user", UID, 0, 3)], default))).StatusCode);

        using var created = await member.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { });
        created.EnsureSuccessStatusCode();
        var url = "/api/agent/conversations/" + (await created.Content.ReadFromJsonAsync<AgentConversation>())!.Id;
        using var sent = await member.SendAsync(HttpMethod.Post, url + "/turns", new { clientId = "lookup", question = "查询投稿评论" });
        sent.EnsureSuccessStatusCode();
        var turn = (await sent.Content.ReadFromJsonAsync<AgentTurn>())!;
        var store = site.App.Services.GetRequiredService<AgentConversationStore>();
        const int VERSION = AgentExecutionProtocol.FROZEN_PROMPTS_VERSION;
        var lease = JsonSerializer.SerializeToNode(await store.PollAsync("worker", VERSION, default), JsonFiles.Options)!;
        var attempt = lease["attempt"]!.GetValue<int>();
        var token = lease["lease"]!.GetValue<string>();
        var input = JsonSerializer.SerializeToNode(await store.InputAsync("worker", turn.Id, attempt, token, VERSION, default), JsonFiles.Options)!;
        var functions = input["tools"]!.AsArray().ToDictionary(t => t!["function"]!["name"]!.ToString(), t => t!["function"]!);
        Assert.Contains("read_video_comments", functions.Keys);
        var schema = functions["search_audience"]["parameters"]!;
        Assert.Equal("videoComments", Assert.Single(schema["properties"]!["source"]!["enum"]!.AsArray())!.ToString());
        Assert.Contains(schema["required"]!.AsArray(), node => node!.ToString() == "source");

        var updated = reply with { Text = "下一次采集已编辑" };
        await archive.WritePageAsync(new() { StreamerId = "a", Bvid = BV, VideoTitle = job.VideoTitle },
            new("123", ROOT, 1, 20, false, [updated]), observed.AddHours(1), default);
        var call = new JsonObject { ["name"] = "read_video_comments", ["arguments"] = new JsonObject { ["uid"] = UID } };
        Task<object> ReadReceiptAsync() => store.ToolAsync("worker", turn.Id, attempt, token, "comment-lookup", call, default);
        var receipt = JsonSerializer.SerializeToNode(await ReadReceiptAsync(), JsonFiles.Options)!;
        var entry = Assert.Single(receipt["value"]!["items"]!.AsArray())!;
        Assert.Equal("原始楼中楼", entry["text"]!.ToString());
        Assert.Equal(ROOT, entry["rootRpid"]!.ToString());
        Assert.Equal(ROOT, entry["parentRpid"]!.ToString());
        Assert.Equal($"https://www.bilibili.com/video/{BV}/#reply{REPLY}", entry["url"]!.ToString());
        var current = await tools.ReadAsync(reader.Id, "read_video_comments", new() { ["rpid"] = REPLY, ["bvid"] = BV }, DateTime.UtcNow, default);
        Assert.Equal(updated.Text, Assert.Single(current["items"]!.AsArray())!["text"]!.ToString());

        await GrantAsync(PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS);
        var liveOnlyCandidates = await member.Client.GetFromJsonAsync<JsonObject>("/api/agent/mentions?kind=user&q=" + UID);
        Assert.Empty(liveOnlyCandidates!["items"]!.AsArray());
        Assert.Equal(403, (await Assert.ThrowsAsync<InfrastructureException>(ReadReceiptAsync)).StatusCode);
        using var hidden = await member.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
    }
}
