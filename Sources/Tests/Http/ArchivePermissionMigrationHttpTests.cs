using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证 0.7 档案权限升级对账号、注册默认值和已发布的 Agent 历史生效。</summary>
public sealed class ArchivePermissionMigrationHttpTests
{
    /// <summary>保留原本可读的账号，合并冻结权限，重跑迁移不会重复注销会话。</summary>
    [MongoHttpFact]
    public async Task MergesEffectiveReadAccessAndFrozenRequirementsOnce()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var snapshot = await CreateAccountAsync(fixture, "snapshot", PermissionIds.VIEW_ARCHIVE_SNAPSHOTS);
        var live = await CreateAccountAsync(fixture, "live", PermissionIds.VIEW_LIVE_ARCHIVES);
        var combined = await CreateAccountAsync(fixture, "combined", PermissionIds.VIEW_LIVE_ARCHIVES,
            PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE, PermissionIds.DOWNLOAD_LIVE_ARCHIVES);
        var audience = await CreateAccountAsync(fixture, "audience", PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE);
        var download = await CreateAccountAsync(fixture, "download", PermissionIds.DOWNLOAD_LIVE_ARCHIVES);
        var evidenceRights = new[] { PermissionIds.AGENT_USE, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE };
        var conversation = new AgentConversation { OwnerId = snapshot.Id, Title = "旧版档案分析", RequiredPermissions = evidenceRights };
        var turn = new AgentTurn { OwnerId = snapshot.Id, ConversationId = conversation.Id, ScopeTracked = true,
            State = "Completed", Draft = "历史分析结果", RequiredPermissions = evidenceRights };
        var share = new AgentConversationShare { ConversationId = conversation.Id, OwnerId = snapshot.Id, ThroughTurnId = turn.Id,
            Token = Guid.NewGuid().ToString("N"), Revision = "revision", RequiredPermissions = evidenceRights };
        var sharedTurn = new AgentSharedTurn { ShareId = share.Id, ConversationId = conversation.Id,
            Revision = share.Revision, Draft = turn.Draft, State = turn.State };
        await fixture.Context.Collection<AgentConversation>("agent_conversations").InsertOneAsync(conversation);
        await fixture.Context.Collection<AgentTurn>("agent_turns").InsertOneAsync(turn);
        await fixture.Context.Collection<AgentConversationShare>("agent_shares").InsertOneAsync(share);
        await fixture.Context.Collection<AgentSharedTurn>("agent_shared_turns").InsertOneAsync(sharedTurn);

        await SetLegacyRegistrationAsync(fixture, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.DOWNLOAD_LIVE_ARCHIVES,
            PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE, PermissionIds.CREATE_CLIPS);
        var expectedRights = new PermissionSet([PermissionIds.AGENT_USE, PermissionIds.VIEW_LIVE_ARCHIVES]);
        var expectedDefaults = new PermissionSet([PermissionIds.CREATE_CLIPS, PermissionIds.VIEW_LIVE_ARCHIVES]);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await RestartFromLegacyAsync(fixture);
            await AssertAccountAsync(fixture, snapshot.Id, expectedRights, 1);
            await AssertAccountAsync(fixture, live.Id, expectedRights, 0);
            await AssertAccountAsync(fixture, combined.Id, expectedRights, 1);
            await AssertAccountAsync(fixture, audience.Id, new([PermissionIds.AGENT_USE]), 1);
            await AssertAccountAsync(fixture, download.Id, new([PermissionIds.AGENT_USE]), 1);
            foreach (var (collection, id) in new[] { ("agent_conversations", conversation.Id), ("agent_turns", turn.Id), ("agent_shares", share.Id) })
            {
                var row = await fixture.Context.Collection<BsonDocument>(collection).Find(new BsonDocument("_id", id)).SingleAsync();
                Assert.Equal(expectedRights.ToArray(), row["RequiredPermissions"].AsBsonArray.Select(item => item.AsString).Order().ToArray());
            }
            var saved = JsonNode.Parse(await File.ReadAllTextAsync(fixture.ConfigFile))!["defaultUserPermissions"]!.AsArray();
            Assert.Equal(expectedDefaults, new PermissionSet(saved.Select(value => value!.GetValue<string>())));
        }

        var reader = fixture.NewBrowser();
        await reader.LoginAsync(snapshot.Email, HttpServerFixture.USER_PASSWORD);
        var history = await reader.Client.GetFromJsonAsync<JsonObject>($"/api/agent/conversations/{conversation.Id}");
        Assert.Equal(turn.Draft, Assert.Single(history!["turns"]!.AsArray())!["draft"]!.GetValue<string>());
        var sharing = await reader.Client.GetFromJsonAsync<JsonObject>($"/api/agent/share-links/{share.Token}");
        Assert.Equal(turn.Draft, Assert.Single(sharing!["turns"]!.AsArray())!["draft"]!.GetValue<string>());
        using var archives = await reader.Client.GetAsync("/api/live-archives");
        Assert.Equal(HttpStatusCode.OK, archives.StatusCode);

        var restricted = fixture.NewBrowser();
        await restricted.LoginAsync(download.Email, HttpServerFixture.USER_PASSWORD);
        using var blockedArchive = await restricted.Client.GetAsync("/api/live-archives");
        using var blockedShare = await restricted.Client.GetAsync($"/api/agent/share-links/{share.Token}");
        Assert.Equal(HttpStatusCode.Forbidden, blockedArchive.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, blockedShare.StatusCode);
        await AssertNewRegistrationAsync(fixture, expectedDefaults);
    }

    /// <summary>独立的旧下载或观众明细权限都不会使新注册账号获得档案查看权。</summary>
    [MongoHttpFact]
    public async Task RegistrationDefaultsWithoutAnEffectiveReadGrantRemainRestricted()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await SetLegacyRegistrationAsync(fixture, PermissionIds.DOWNLOAD_LIVE_ARCHIVES,
            PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE, PermissionIds.CREATE_CLIPS);
        await RestartFromLegacyAsync(fixture);
        await AssertNewRegistrationAsync(fixture, new([PermissionIds.CREATE_CLIPS]));
    }

    private static async Task<UserAccount> CreateAccountAsync(HttpServerFixture fixture, string name, params string[] permissions)
    {
        var user = await fixture.CreateUserAsync(name + "@example.test");
        await fixture.Context.Collection<UserAccount>("users").UpdateOneAsync(row => row.Id == user.Id,
            Builders<UserAccount>.Update.Set(row => row.Permissions, new PermissionSet(permissions.Append(PermissionIds.AGENT_USE))));
        return user;
    }

    private static async Task AssertAccountAsync(HttpServerFixture fixture, string id, PermissionSet expected, long version)
    {
        var user = await fixture.Context.Collection<UserAccount>("users").Find(row => row.Id == id).SingleAsync();
        Assert.Equal(expected, user.Permissions);
        Assert.Equal(version, user.SessionVersion);
    }

    private static async Task SetLegacyRegistrationAsync(HttpServerFixture fixture, params string[] defaults)
    {
        var config = JsonNode.Parse(await File.ReadAllTextAsync(fixture.ConfigFile))!.AsObject();
        config["defaultUserPermissions"] = new JsonArray(defaults.Select(value => JsonValue.Create(value)).ToArray());
        config["registrationEnabled"] = true;
        config["registrationEmailVerificationRequired"] = false;
        config["registrationInvitationRequired"] = false;
        await File.WriteAllTextAsync(fixture.ConfigFile, config.ToJsonString());
    }

    private static async Task RestartFromLegacyAsync(HttpServerFixture fixture)
    {
        var server = new BsonDocument("_id", "server");
        await fixture.Context.Collection<BsonDocument>("schema_migrations").UpdateOneAsync(server, Builders<BsonDocument>.Update.Set("Version", "0.7"));
        await fixture.RestartAsync();
        var migrated = await fixture.Context.Collection<BsonDocument>("schema_migrations").Find(server).SingleAsync();
        Assert.Equal("0.8", migrated["Version"].AsString);
    }

    private static async Task AssertNewRegistrationAsync(HttpServerFixture fixture, PermissionSet defaults)
    {
        var browser = fixture.NewBrowser();
        await browser.RefreshCsrfAsync();
        const string EMAIL = "new-member@example.test";
        using var registered = await browser.SendAsync(HttpMethod.Post, "/api/auth/register", new
        {
            email = EMAIL, displayName = "新成员", password = HttpServerFixture.USER_PASSWORD
        });
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        var user = await fixture.Context.Collection<UserAccount>("users").Find(row => row.Email == EMAIL).SingleAsync();
        Assert.Equal(defaults, user.Permissions);
    }
}
