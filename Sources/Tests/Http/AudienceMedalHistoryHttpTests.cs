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
        await VerifyTimelineAsync(fixture, browser.Client, url, first, later);
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        Assert.False(await eligible.ContainsAsync(UID, default));
        using var hidden = await browser.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var hiddenTimeline = await browser.Client.GetAsync(url + "/timeline");
        using var hiddenDetail = await browser.Client.GetAsync(url + "/observations/first");
        Assert.Equal(HttpStatusCode.NotFound, hiddenTimeline.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hiddenDetail.StatusCode);
        await accounts.UpdateOneAsync(user => user.Id == actor.Id, Builders<UserAccount>.Update.Set(user => user.Permissions,
            new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_RECORDINGS])));
        Assert.Equal(403, (await Assert.ThrowsAsync<InfrastructureException>(() =>
            tools.ReadAsync(actor.Id, "read_fan_medal_history", args, now, default))).StatusCode);
        using var forbiddenTimeline = await browser.Client.GetAsync(url + "/timeline");
        using var forbiddenDetail = await browser.Client.GetAsync(url + "/observations/first");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenTimeline.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenDetail.StatusCode);
    }

    private static async Task VerifyTimelineAsync(HttpServerFixture fixture, HttpClient client, string url,
        AudienceMedalSnapshot first, AudienceMedalSnapshot later)
    {
        var snapshots = fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        var failed = later with { Id = "failed", Status = "Failed", Medals = [], Error = "ApiError" };
        var hidden = later with { Id = "hidden", Status = "Hidden", Medals = [] };
        var future = later with { Id = "future", ObservedAtUtc = DateTime.UtcNow.AddDays(1) };
        var worn = Enumerable.Range(0, 21).Select(index => first with
        {
            Id = $"worn-{index:D2}", ObservedAtUtc = first.ObservedAtUtc.AddSeconds(index + 1),
            Status = "WornOnly", Medals = [first.Medals[1]]
        }).ToArray();
        await snapshots.InsertManyAsync([hidden, failed, future, .. worn]);

        var timeline = await client.GetFromJsonAsync<JsonArray>(url + "/timeline");
        Assert.NotNull(timeline);
        Assert.Equal(new[] { first.Id }.Concat(worn.Select(item => item.Id)).Concat([failed.Id, hidden.Id, later.Id]),
            timeline.Select(marker => marker!["id"]!.GetValue<string>()));
        Assert.All(timeline, marker => Assert.Equal(new[] { "id", "observedAtUtc", "status" },
            marker!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal)));

        var detail = await client.GetFromJsonAsync<JsonObject>(url + "/observations/" + first.Id);
        Assert.Equal(first.Uid, detail!["uid"]!.GetValue<string>());
        Assert.Equal(5, detail["medals"]![0]!["level"]!.GetValue<int>());
        Assert.DoesNotContain(first.AccountId, detail.ToJsonString());
        var failure = await client.GetFromJsonAsync<JsonObject>(url + "/observations/" + failed.Id);
        Assert.Equal("Failed", failure!["status"]!.GetValue<string>());
        Assert.Equal("ApiError", failure["error"]!.GetValue<string>());
        Assert.Empty(failure["medals"]!.AsArray());
        var otherUser = "/api/operations-analytics/audience/42/medals";
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(otherUser + "/timeline"))!);
        using var otherDetail = await client.GetAsync(otherUser + "/observations/" + first.Id);
        using var futureDetail = await client.GetAsync(url + "/observations/" + future.Id);
        Assert.Equal(HttpStatusCode.NotFound, otherDetail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, futureDetail.StatusCode);
    }
}
