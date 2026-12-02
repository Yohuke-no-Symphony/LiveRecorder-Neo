using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AudienceMedalHistoryHttpTests
{
    [MongoHttpFact]
    public async Task SharesVisibleHistoryWithAgentAndFreezesComparisonsAtTurnTime()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var actor = await fixture.CreateUserAsync("medal-history@example.test");
        var accounts = fixture.Context.Collection<UserAccount>("users");
        await accounts.UpdateOneAsync(user => user.Id == actor.Id, Builders<UserAccount>.Update.Set(user => user.Permissions,
            new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS])));
        const string UID = "9007199254740993";
        var now = DateTime.UtcNow;
        var session = new BroadcastSession { DirectoryPath = "medal-history", StartedAtUtc = now.AddDays(-5), RoomId = 123 };
        var sessions = fixture.Context.Collection<BroadcastSession>("sessions");
        await sessions.InsertOneAsync(session);
        var archive = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕");
        Directory.CreateDirectory(archive);
        var events = new[] { UID, UID, "42" }.Select((uid, i) => JsonSerializer.Serialize(new RecordedEventEnvelope
        {
            EventId = "chat-" + i, Sequence = i + 1, OffsetMs = i * 1000, Kind = "Danmu",
            UserId = uid, UserName = "观众" + i, Text = "互动", ReceivedAtUtc = session.StartedAtUtc.AddSeconds(i)
        }, JsonFiles.Options));
        await File.WriteAllLinesAsync(Path.Combine(archive, "事件.jsonl"), events);
        await fixture.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshSessionAsync(session.Id, default);
        var eligible = fixture.App.Services.GetRequiredService<AudienceMedalEligibility>();
        var known = new List<string>();
        await foreach (var uid in eligible.EnumerateAsync(default))
        {
            known.Add(uid);
        }
        Assert.Equal(new[] { "42", UID }, known);

        var first = new AudienceMedalSnapshot { Id = "first", Uid = UID, ObservedAtUtc = now.AddDays(-2), AccountId = "private-binding",
            Status = "Complete", Medals = [new("99", "主播甲", "甲牌", 5, false), new("88", "主播乙", "乙牌", 3, true)] };
        var later = first with { Id = "later", ObservedAtUtc = now.AddMinutes(-10), Status = "Partial",
            Medals = [new("99", "主播甲", "新名", 11, true)] };
        await fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION).InsertManyAsync([first, later]);

        var browser = fixture.NewBrowser();
        await browser.LoginAsync(actor.Email, HttpServerFixture.USER_PASSWORD);
        var url = $"/api/operations-analytics/audience/{UID}/medals";
        var history = await browser.Client.GetFromJsonAsync<JsonObject>(url);
        Assert.Equal(2, history!["total"]!.GetValue<int>());
        Assert.DoesNotContain("private-binding", history.ToJsonString());
        var diff = await browser.Client.GetFromJsonAsync<JsonObject>(url + "/compare?beforeId=first&afterId=later");
        Assert.Equal(new[] { "LevelChanged", "Renamed" }, diff!["changes"]!.AsArray().Select(change => change!["kind"]!.ToString()));
        var tools = fixture.App.Services.GetRequiredService<AgentDataTools>();
        var args = new JsonObject { ["uid"] = UID, ["streamerUid"] = "99" };
        var cutoff = now.AddDays(-1);
        var frozen = await tools.ReadAsync(actor.Id, "read_fan_medal_history", args, cutoff, default);
        Assert.Equal("first", Assert.Single(frozen["items"]!.AsArray())!["id"]!.ToString());
        Assert.Equal(session.Id, Assert.Single(frozen["sourceSessionIds"]!.AsArray())!.ToString());
        var future = new JsonObject { ["uid"] = UID, ["beforeId"] = "first", ["afterId"] = "later" };
        Assert.Equal(404, (await Assert.ThrowsAsync<InfrastructureException>(() =>
            tools.ReadAsync(actor.Id, "read_fan_medal_history", future, cutoff, default))).StatusCode);
        var crossUser = await browser.Client.GetAsync("/api/operations-analytics/audience/42/medals/compare?beforeId=first&afterId=later");
        Assert.Equal(HttpStatusCode.NotFound, crossUser.StatusCode);
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        Assert.False(await eligible.ContainsAsync(UID, default));
        using var hidden = await browser.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        await accounts.UpdateOneAsync(user => user.Id == actor.Id, Builders<UserAccount>.Update.Set(user => user.Permissions,
            new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        Assert.Equal(403, (await Assert.ThrowsAsync<InfrastructureException>(() =>
            tools.ReadAsync(actor.Id, "read_fan_medal_history", args, now, default))).StatusCode);
    }
}
