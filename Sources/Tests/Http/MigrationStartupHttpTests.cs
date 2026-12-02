using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Xunit;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class MigrationStartupHttpTests
{
    [MongoHttpFact]
    public async Task RetiresOnlyReportGenerationAndPreservesMarkerLeasesAndPromptPreferences()
    {
        await using var site = await HttpServerFixture.CreateAsync();
        await site.InstallAsync();
        var data = site.Context.Database;
        var jobs = data.GetCollection<BsonDocument>("ai_analysis_jobs");
        var marker = new BsonDocument { { "_id", "markers" }, { "Purpose", "LiveMarkers" }, { "State", "Running" },
            { "LeaseOwner", "original-worker" }, { "LeaseUntilUtc", DateTime.UtcNow.AddHours(1) }, { "RequestInFlight", true } };
        await jobs.InsertManyAsync([
            new() { { "_id", "legacy" }, { "State", "Queued" }, { "ActiveKey", "recording" } },
            new() { { "_id", "paid" }, { "State", "Running" }, { "Purpose", "AudiencePreferences" },
                { "RequestInFlight", true }, { "PromptTokens", 321 }, { "Result", new BsonDocument("Translation", "old") } },
            new() { { "_id", "translation" }, { "Purpose", "ReportTranslation" }, { "State", "Queued" } },
            new() { { "_id", "history" }, { "Purpose", "Analysis" }, { "State", "Completed" } },
            marker
        ]);
        var chats = data.GetCollection<BsonDocument>("agent_conversations");
        await chats.InsertOneAsync(new() { { "_id", "saved-chat" }, { "PresetId", "preset" },
            { "RequiredPermissions", new BsonArray { PermissionIds.AGENT_USE, PermissionIds.VIEW_ANALYTICS, PermissionIds.GENERATE_ANALYTICS } } });
        var schema = data.GetCollection<BsonDocument>("schema_migrations");
        DateTime? firstFinished = null;
        for (var run = 0; run < 2; run++)
        {
            await schema.UpdateOneAsync(new BsonDocument("_id", "server"), Builders<BsonDocument>.Update.Set("Version", "0.5"));
            await site.RestartAsync();
            var saved = (await jobs.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync()).ToDictionary(doc => doc["_id"].AsString);
            Assert.Equal("Cancelled", saved["legacy"]["State"].AsString);
            Assert.False(saved["legacy"].Contains("ActiveKey"));
            Assert.Equal("Cancelled", saved["translation"]["State"].AsString);
            var paid = saved["paid"];
            Assert.Equal("Interrupted", paid["State"].AsString);
            Assert.True(paid["RequestInFlight"].AsBoolean);
            Assert.Equal(321, paid["PromptTokens"].AsInt32);
            Assert.Equal("old", paid["Result"]["Translation"].AsString);
            firstFinished ??= paid["FinishedAtUtc"].ToUniversalTime();
            Assert.Equal(firstFinished, paid["FinishedAtUtc"].ToUniversalTime());
            Assert.Equal("Completed", saved["history"]["State"].AsString);
            Assert.Equal(marker["LeaseOwner"], saved["markers"]["LeaseOwner"]);
            Assert.Equal("Running", saved["markers"]["State"].AsString);
            var chat = await chats.Find(new BsonDocument("_id", "saved-chat")).SingleAsync();
            Assert.Equal("preset", chat["PresetId"].AsString);
            Assert.Equal(new BsonArray { PermissionIds.AGENT_USE, PermissionIds.VIEW_ANALYTICS }, chat["RequiredPermissions"]);
        }
    }

    [Fact]
    public async Task InstalledServerKeepsDiagnosticsWhenItCannotReadTheDataVersion()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        var persisted = fixture.PrepareCommittedStorage();
        await persisted.Bootstrap.SaveAsync(new BootstrapConfiguration
        {
            Installed = true,
            DatabaseName = fixture.DatabaseName,
            MongoConnectionString = "mongodb://127.0.0.1:1",
        });
        await fixture.RestartAsync();

        using var health = await fixture.Admin.Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var status = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>("/api/setup/status");
        Assert.True(status!["installed"]!.GetValue<bool>());
        var session = await fixture.Admin.RefreshCsrfAsync();
        Assert.Null(session["user"]);
        using var setup = await fixture.Admin.SendAsync(HttpMethod.Post, "/api/setup", fixture.SetupRequest());
        Assert.Equal(HttpStatusCode.Conflict, setup.StatusCode);
        using var api = await fixture.Admin.Client.GetAsync("/api/sessions");
        using var hub = await fixture.Admin.SendAsync(HttpMethod.Post, "/hubs/status/negotiate");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, api.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, hub.StatusCode);
    }
}
