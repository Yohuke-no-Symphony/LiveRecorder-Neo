using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证 Agent 候选目录、录像绑定与历史会话的可见范围。</summary>
public sealed class AgentMentionHttpTests
{
    [MongoHttpFact]
    public async Task SearchesVisibleSessionsAndRoomsByKindAndResolvesTheRoomAvatar()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var user = await site.CreateUserAsync("session-reader@example.test");
        await site.Context.Collection<UserAccount>("users").UpdateOneAsync(u => u.Id == user.Id,
            Builders<UserAccount>.Update.Set(u => u.Permissions, new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        using var member = site.NewBrowser();
        await member.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        var room = new Streamer { RoomId = 3819, Name = "Moon", AvatarRelativePath = "mention-avatar.png" };
        Directory.CreateDirectory(site.StoragePath);
        byte[] avatar = [137, 80, 78, 71];
        await File.WriteAllBytesAsync(Path.Combine(site.StoragePath, room.AvatarRelativePath), avatar);
        var streamers = site.Context.Collection<Streamer>("streamers");
        await streamers.InsertOneAsync(room);
        var now = DateTime.UtcNow;
        var first = new BroadcastSession { Title = "Moon", StreamerId = room.Id, RoomId = room.RoomId, StartedAtUtc = now.AddDays(-1) };
        var second = new BroadcastSession { Title = first.Title, StreamerId = room.Id, RoomId = room.RoomId, StartedAtUtc = now.AddHours(-1) };
        var untitled = new BroadcastSession { StreamerId = room.Id, StartedAtUtc = now.AddHours(-3) };
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        await sessions.InsertManyAsync([first, second, untitled,
            new() { Title = first.Title, IsHidden = true }, new() { Title = first.Title, IsTrashed = true },
            new() { Title = first.Title, ProjectionReady = false }]);
        await site.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshRoomAsync(room, default);

        var recordings = await CandidatesAsync(member, "q=moon&kind=session");
        Assert.Equal(new[] { second.Id, first.Id }, recordings.Select(row => row!["id"]!.GetValue<string>()));
        foreach (var item in recordings)
        {
            Assert.Equal("session", item!["kind"]!.GetValue<string>());
            Assert.Equal(room.Name, item["streamerName"]!.GetValue<string>());
            Assert.True(item["startedAtUtc"]!.GetValue<DateTime>() < now);
        }
        var unnamed = Assert.Single(await CandidatesAsync(member, "kind=session&q=" + untitled.Id));
        Assert.Equal(untitled.Id, unnamed!["name"]!.GetValue<string>());
        Assert.Equal("3819", Assert.Single(await CandidatesAsync(member, "q=moon&kind=room"))!["id"]!.GetValue<string>());
        Assert.Equal(3, (await CandidatesAsync(member, "q=moon")).Count);
        using var audience = await member.Client.GetAsync("/api/agent/mentions?kind=user");
        Assert.Equal(HttpStatusCode.Forbidden, audience.StatusCode);
        using var invalid = await member.Client.GetAsync("/api/agent/mentions?kind=account");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        const string AVATAR_URL = "/api/rooms/3819/avatar";
        Assert.Equal(avatar, await member.Client.GetByteArrayAsync(AVATAR_URL));
        await streamers.UpdateOneAsync(s => s.Id == room.Id, Builders<Streamer>.Update.Set(s => s.IsMonitored, false));
        Assert.Equal(avatar, await member.Client.GetByteArrayAsync(AVATAR_URL));
        await sessions.UpdateManyAsync(s => s.StreamerId == room.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        using var retired = await member.Client.GetAsync(AVATAR_URL);
        Assert.Equal(HttpStatusCode.NotFound, retired.StatusCode);
    }

    [MongoHttpFact]
    public async Task SessionQuestionAndGuidanceBindRealSourcesAndRecheckVisibility()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        await site.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        using var settings = await site.Admin.SendAsync(HttpMethod.Put, "/api/settings/agent", new AiSettings
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://agent.test/v1", Model = "bind-only", ApiKey = "test-key"
        });
        settings.EnsureSuccessStatusCode();
        var sessions = site.Context.Collection<BroadcastSession>("sessions");
        var first = new BroadcastSession { Title = "歌回", StartedAtUtc = DateTime.UtcNow.AddDays(-1) };
        var second = new BroadcastSession { Title = first.Title, StartedAtUtc = DateTime.UtcNow.AddDays(-2) };
        await sessions.InsertManyAsync([first, second]);
        using var created = await site.Admin.SendAsync(HttpMethod.Post, "/api/agent/conversations", new { });
        created.EnsureSuccessStatusCode();
        var chat = (await created.Content.ReadFromJsonAsync<AgentConversation>())!;
        var url = "/api/agent/conversations/" + chat.Id;
        var mention = new { kind = "session", first.Id, start = 0, length = 3 };
        using var sent = await site.Admin.SendAsync(HttpMethod.Post, url + "/turns",
            new { clientId = "first", question = "@歌回", mentions = new[] { mention } });
        sent.EnsureSuccessStatusCode();
        var turn = (await sent.Content.ReadFromJsonAsync<AgentTurn>())!;
        var steerUrl = $"{url}/turns/{turn.Id}/steer";
        var guidance = new { text = "@歌回", mentions = new[] { new { mention.kind, second.Id, mention.start, mention.length } } };
        await sessions.UpdateOneAsync(s => s.Id == second.Id, Builders<BroadcastSession>.Update.Set(s => s.IsTrashed, true));
        using var trashed = await site.Admin.SendAsync(HttpMethod.Post, steerUrl, guidance);
        Assert.Equal(HttpStatusCode.NotFound, trashed.StatusCode);
        await sessions.UpdateOneAsync(s => s.Id == second.Id, Builders<BroadcastSession>.Update.Set(s => s.IsTrashed, false));
        using var steered = await site.Admin.SendAsync(HttpMethod.Post, steerUrl, guidance);
        steered.EnsureSuccessStatusCode();
        var stored = await site.Context.Collection<AgentTurn>("agent_turns").Find(t => t.Id == turn.Id).SingleAsync();
        Assert.Equal(first.Id, JsonNode.Parse(stored.ModelQuestion)!["mentions"]![0]!["id"]!.ToString());
        Assert.Equal(second.Id, JsonNode.Parse(Assert.Single(stored.ModelGuidance))!["mentions"]![0]!["id"]!.ToString());
        Assert.Equal(new[] { first.Id, second.Id }.Order(), stored.SourceSessionIds.Order());
        Assert.Equal(second.Id, Assert.Single(Assert.Single(stored.GuidanceMentions)).Id);
        await sessions.UpdateOneAsync(s => s.Id == second.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        using var hidden = await site.Admin.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    private static async Task<JsonArray> CandidatesAsync(HttpBrowser member, string query)
    {
        var page = await member.Client.GetFromJsonAsync<JsonObject>("/api/agent/mentions?" + query);
        return page!["items"]!.AsArray();
    }
}
