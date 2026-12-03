using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

[Migration("0.7", "0.8")]
internal sealed class ArchivePermissionMigration(ISettingsStore settingsStore) : IMigration
{
    private static readonly string[] Retired =
    [
        PermissionIds.DOWNLOAD_LIVE_ARCHIVES, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS,
        PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE
    ];

    private static readonly string[] AgentCollections = ["agent_conversations", "agent_turns", "agent_shares"];

    /// <inheritdoc />
    public async Task PrepareAsync(MigrationContext context, CancellationToken cancellationToken)
    {
        if (context.InstallingSettings is { } installing)
        {
            UpdateDefaults(installing);
        }
        else
        {
            await settingsStore.UpdateAsync(UpdateDefaults, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task MigrateAsync(MigrationContext context, CancellationToken cancellationToken)
    {
        var users = context.Database.GetCollection<BsonDocument>("users");
        var filter = Builders<BsonDocument>.Filter;
        var old = filter.AnyIn("Permissions", Retired);
        var hadSnapshotAccess = filter.Eq("Permissions", PermissionIds.VIEW_ARCHIVE_SNAPSHOTS);
        await users.UpdateManyAsync(old & hadSnapshotAccess, Merge("Permissions", true, true), cancellationToken: cancellationToken);
        await users.UpdateManyAsync(old, Merge("Permissions", false, true), cancellationToken: cancellationToken);
        foreach (var name in AgentCollections)
        {
            await context.Database.GetCollection<BsonDocument>(name).UpdateManyAsync(filter.AnyIn("RequiredPermissions", Retired),
                Merge("RequiredPermissions", true, false), cancellationToken: cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task VerifyAsync(MigrationContext context, CancellationToken cancellationToken)
    {
        foreach (var name in AgentCollections.Prepend("users"))
        {
            var field = name == "users" ? "Permissions" : "RequiredPermissions";
            if (await context.Database.GetCollection<BsonDocument>(name).Find(Builders<BsonDocument>.Filter.AnyIn(field, Retired))
                    .AnyAsync(cancellationToken))
            {
                throw new InvalidDataException($"Retired archive permissions remain in {name}.");
            }
        }
    }

    private static ServerSettings UpdateDefaults(ServerSettings settings)
    {
        var old = settings.DefaultUserPermissions;
        var remaining = old.Except(Retired);
        settings.DefaultUserPermissions = new(old.Contains(PermissionIds.VIEW_ARCHIVE_SNAPSHOTS)
            ? remaining.Append(PermissionIds.VIEW_LIVE_ARCHIVES) : remaining);
        return settings;
    }

    private static UpdateDefinition<BsonDocument> Merge(string field, bool includeView, bool invalidateSession)
    {
        var retained = new BsonDocument("$setDifference", new BsonArray { "$" + field, new BsonArray(Retired) });
        var fields = new BsonDocument(field, includeView
            ? new BsonDocument("$setUnion", new BsonArray { retained, new BsonArray { PermissionIds.VIEW_LIVE_ARCHIVES } })
            : retained);
        if (invalidateSession)
        {
            fields["SessionVersion"] = new BsonDocument("$add", new BsonArray
            {
                new BsonDocument("$ifNull", new BsonArray { "$SessionVersion", 0L }), 1L
            });
        }
        return Builders<BsonDocument>.Update.Pipeline(new[] { new BsonDocument("$set", fields) });
    }
}
