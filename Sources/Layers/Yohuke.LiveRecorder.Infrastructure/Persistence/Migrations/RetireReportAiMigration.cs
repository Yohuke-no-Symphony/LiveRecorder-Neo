using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

/// <summary>收束旧报告任务，同时保留历史结果、计费记录和直播标记租约。</summary>
[Migration("0.5", "0.6")]
internal sealed class RetireReportAiMigration(ISettingsStore settingsStore, TimeProvider clock) : IMigration
{
    private const string RETIRED_PERMISSION = PermissionIds.GENERATE_ANALYTICS;
    private static readonly FilterDefinitionBuilder<BsonDocument> Filter = Builders<BsonDocument>.Filter;
    private static readonly FilterDefinition<BsonDocument> Reports = Filter.Exists("Purpose", false) |
        Filter.In("Purpose", new[] { AiJobPurposes.ANALYSIS, AiJobPurposes.AUDIENCE_PREFERENCES, "ReportTranslation" });
    private static readonly string[] InProgress = ["Running", "AwaitingReply", "Publishing"];

    public async Task PrepareAsync(MigrationContext context, CancellationToken ct)
    {
        if (context.InstallingSettings is { } installing)
        {
            RemoveRetiredDefault(installing);
        }
        else
        {
            await settingsStore.UpdateAsync(RemoveRetiredDefault, ct);
        }
    }

    public async Task MigrateAsync(MigrationContext context, CancellationToken ct)
    {
        var jobs = context.Database.GetCollection<BsonDocument>("ai_analysis_jobs");
        var finish = Builders<BsonDocument>.Update.Set("FinishedAtUtc", clock.GetUtcNow().UtcDateTime)
            .Set("CancelRequested", true).Unset("ActiveKey").Unset("LeaseOwner").Unset("LeaseUntilUtc")
            .Unset("LeaseTokenHash").Unset("RecoveryPreviousLeaseTokenHash");
        await jobs.UpdateManyAsync(Reports & Filter.Eq("State", "Queued"),
            finish.Set("State", "Cancelled").Set("ErrorCode", "AI_CANCELLED"), cancellationToken: ct);
        await jobs.UpdateManyAsync(Reports & Filter.In("State", InProgress),
            finish.Set("State", "Interrupted").Set("ErrorCode", "AI_CANCELLED"), cancellationToken: ct);

        await context.Database.GetCollection<BsonDocument>("users").UpdateManyAsync(Filter.Eq("Permissions", RETIRED_PERMISSION),
            Builders<BsonDocument>.Update.Pull("Permissions", RETIRED_PERMISSION).Inc("SessionVersion", 1L), cancellationToken: ct);
        foreach (var name in new[] { "agent_turns", "agent_conversations", "agent_shares" })
        {
            await context.Database.GetCollection<BsonDocument>(name).UpdateManyAsync(Filter.Eq("RequiredPermissions", RETIRED_PERMISSION),
                Builders<BsonDocument>.Update.Pull("RequiredPermissions", RETIRED_PERMISSION), cancellationToken: ct);
        }
    }

    public async Task VerifyAsync(MigrationContext context, CancellationToken ct)
    {
        var jobs = context.Database.GetCollection<BsonDocument>("ai_analysis_jobs");
        if (await jobs.Find(Reports & Filter.In("State", InProgress.Append("Queued"))).AnyAsync(ct))
        {
            throw new InvalidDataException("Retired AI reports are still active.");
        }
    }

    private static ServerSettings RemoveRetiredDefault(ServerSettings settings)
    {
        settings.DefaultUserPermissions = new(settings.DefaultUserPermissions.Where(id => id != RETIRED_PERMISSION));
        return settings;
    }
}
