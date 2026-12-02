using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

[Migration("0.2", "0.3")]
internal sealed class OperationsAgentMigration(StartupConfigurationStore configuration) : IMigration
{
    private const int BATCH_SIZE = 32;
    private static readonly string[] RequiredPermissions = [PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS];
    private static readonly FilterDefinition<AiAnalysisJob> OldJobs = Builders<AiAnalysisJob>.Filter.Eq(job => job.Purpose, AiJobPurposes.OPERATIONS_QUESTION);

    public async Task PrepareAsync(MigrationContext context, CancellationToken cancellationToken)
    {
        if (configuration.HasSettings && !configuration.GetSnapshot().AdditionalProperties.Keys.Any(key => key.Equals("agent", StringComparison.OrdinalIgnoreCase)))
        {
            var settings = configuration.ReadSettings();
            settings.Agent = settings.Ai.Copy();
            await configuration.SaveSettingsAsync(settings, cancellationToken);
        }
        var nodes = context.Database.GetCollection<TranscodeWorker>("transcodeWorkers");
        await nodes.UpdateManyAsync(node => node.Kind == "AI", Builders<TranscodeWorker>.Update
            .Set(node => node.Kind, "Analytics").Set(node => node.Capabilities, new WorkerCapabilities())
            .Set(node => node.AppliedConfigurationRevision, 0).Set(node => node.LastSeenAtUtc, null)
            .Set(node => node.ConfigurationError, null).Inc(node => node.ConfigurationRevision, 1), cancellationToken: cancellationToken);
        var accounts = context.Database.GetCollection<UserAccount>("users");
        using var cursor = await accounts.Find(FilterDefinition<UserAccount>.Empty).ToCursorAsync(cancellationToken);
        while (await cursor.MoveNextAsync(cancellationToken))
        {
            foreach (var user in cursor.Current.Where(user => user.Role != "Admin" && !user.Permissions.Contains(PermissionIds.AGENT_USE) &&
                         RequiredPermissions.All(user.Permissions.Contains) && user.Permissions.Contains(PermissionIds.GENERATE_ANALYTICS)))
            {
                var permissions = new PermissionSet(user.Permissions.Append(PermissionIds.AGENT_USE));
                await accounts.UpdateOneAsync(account => account.Id == user.Id && account.SessionVersion == user.SessionVersion,
                    Builders<UserAccount>.Update.Set(account => account.Permissions, permissions).Inc(account => account.SessionVersion, 1),
                    cancellationToken: cancellationToken);
            }
        }
    }

    public async Task MigrateAsync(MigrationContext context, CancellationToken cancellationToken)
    {
        var db = context.Database;
        var jobs = db.GetCollection<AiAnalysisJob>("ai_analysis_jobs");
        var conversations = db.GetCollection<AgentConversation>("agent_conversations");
        var turns = db.GetCollection<AgentTurn>("agent_turns");
        var receipts = db.GetCollection<BsonDocument>("ai_audience_tool_receipts");
        var reports = db.GetCollection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        while (true)
        {
            var batch = await jobs.Find(OldJobs).SortBy(job => job.Id).Limit(BATCH_SIZE).ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                return;
            }
            foreach (var old in batch)
            {
                if (string.IsNullOrWhiteSpace(old.OwnerId) || string.IsNullOrWhiteSpace(old.OperationsReportId) ||
                    string.IsNullOrWhiteSpace(old.Id) || old.Id is "." or ".." || Path.GetFileName(old.Id) != old.Id || old.Id.Contains('\\'))
                {
                    throw new InvalidDataException("A legacy conversation has an invalid identity.");
                }
                var report = await reports.Find(item => item.Id == old.OperationsReportId && item.OwnerId == old.OwnerId)
                    .FirstOrDefaultAsync(cancellationToken);
                var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(old.OwnerId + ":" + old.OperationsReportId)))[..32];
                var rooms = report?.ReportRooms ?? [];
                var roomAliases = (report?.ReportQuery?.RoomIds ?? rooms.Select(room => room.Id).ToArray())
                    .Select((roomId, index) => new OperationsAiRoomAlias(FormattableString.Invariant($"[[room:{index + 1}]]"), roomId)).ToArray();
                var turn = LegacyView(old, roomAliases);
                var labels = roomAliases.ToDictionary(item => item.Alias, item => rooms.FirstOrDefault(room => room.Id == item.RoomId)?.Name ?? item.RoomId,
                    StringComparer.Ordinal);
                foreach (var user in turn.UserAliases)
                {
                    labels[user.Alias] = user.Name;
                }
                var time = old.FinishedAtUtc ?? old.LastProgressAtUtc ?? old.CreatedAtUtc;
                var dependencies = await ReadDependenciesAsync(context, report, cancellationToken);
                var required = RequiredPermissions.AsEnumerable();
                if (old.OperationsQuestionActivities.Any(item => item.Tool == "get_session_metrics") ||
                    await receipts.Find(new BsonDocument { { "JobId", old.Id }, { "RequiresSessionAnalytics", true } }).AnyAsync(cancellationToken))
                {
                    required = required.Append(PermissionIds.VIEW_ANALYTICS);
                }
                var update = Builders<AgentConversation>.Update.SetOnInsert(c => c.OwnerId, old.OwnerId)
                    .SetOnInsert(c => c.Deleted, false).SetOnInsert(c => c.Initializing, false).SetOnInsert(c => c.WorkspaceCleaned, false)
                    .SetOnInsert(c => c.CatalogCleaned, false)
                    .SetOnInsert(c => c.Title, string.IsNullOrWhiteSpace(report?.Title) ? turn.Question : report.Title)
                    .Min(c => c.CreatedAtUtc, old.CreatedAtUtc).Max(c => c.UpdatedAtUtc, time)
                    .AddToSetEach(c => c.RequiredPermissions, required).AddToSetEach(c => c.SourceSessionIds, dependencies);
                await conversations.UpdateOneAsync(c => c.Id == id, update, new UpdateOptions { IsUpsert = true }, cancellationToken);
                var legacy = JsonSerializer.SerializeToNode(turn, JsonFiles.Options)!.AsObject();
                legacy["displayNames"] = JsonSerializer.SerializeToNode(labels, JsonFiles.Options);
                var migrated = new AgentTurn
                {
                    Id = old.Id, ConversationId = id, OwnerId = old.OwnerId, CreatedAtUtc = old.CreatedAtUtc, UpdatedAtUtc = time,
                    ScopeTracked = true, RequiredPermissions = required.ToArray(), SourceSessionIds = dependencies.ToArray(),
                    Question = Render(turn.Question, labels), ModelQuestion = Render(turn.Question, labels),
                    Draft = Render(turn.Answer?.Text ?? turn.Draft, labels), LegacyJson = legacy.ToJsonString(JsonFiles.Options),
                    State = old.State switch { "Completed" or "Failed" => old.State, "Cancelled" => "Stopped", _ => "Interrupted" },
                    Error = old.ErrorCode,
                    Activities = turn.Activities.Select(activity => new AgentActivity
                    {
                        Id = activity.Id, Name = activity.Tool, Arguments = activity.InputJson ?? "{}", Output = activity.OutputJson ?? "", State = activity.State
                    }).ToList()
                };
                await turns.ReplaceOneAsync(t => t.Id == old.Id && t.OwnerId == old.OwnerId && t.ConversationId == id, migrated,
                    new ReplaceOptions { IsUpsert = true }, cancellationToken);
                if (!await turns.Find(t => t.Id == old.Id && t.LegacyJson == migrated.LegacyJson && t.OwnerId == old.OwnerId).AnyAsync(cancellationToken))
                {
                    throw new InvalidDataException("A migrated turn could not be verified.");
                }
                await receipts.DeleteManyAsync(new BsonDocument("JobId", old.Id), cancellationToken);
                var directory = Path.GetDirectoryName(MediaPaths.Resolve(context.Paths.DataDirectory, Path.Combine("ai", "contexts", old.Id, ".context")))!;
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
                await jobs.DeleteOneAsync(OldJobs & Builders<AiAnalysisJob>.Filter.Eq(job => job.Id, old.Id), cancellationToken);
            }
            await context.SaveCheckpointAsync(batch[^1].Id, cancellationToken);
        }
    }

    private static OperationsAiQuestionTurn LegacyView(AiAnalysisJob job, IReadOnlyList<OperationsAiRoomAlias> aliases) => new()
    {
        Id = job.Id, Revision = job.ExecutionRevision, Question = job.OperationsOriginalQuestion ?? job.OperationsQuestion?.Question ?? "",
        Replies = (job.OperationsQuestion?.Replies ?? []).Select(item =>
            job.OperationsOriginalReplies.FirstOrDefault(original => original.ClientReplyId == item.ClientReplyId) is { } original
                ? item with { Reply = original.Text } : item).ToArray(), UserAliases = job.OperationsUserAliases, State = job.State, Draft = job.OperationsQuestionDraft,
        Answer = job.State == "Completed" ? job.Result.OperationsAnswer : null,
        Clarification = job.State == "AwaitingReply" ? job.Result.OperationsAnswer?.Clarification : null,
        Evidence = job.State == "Completed" ? job.AudienceResultEvidence : [], Activities = job.OperationsQuestionActivities,
        RoomAliases = aliases, CreatedAtUtc = job.CreatedAtUtc, FinishedAtUtc = job.FinishedAtUtc,
        ErrorCode = job.ErrorCode, CancelRequested = job.CancelRequested
    };

    private static string Render(string text, Dictionary<string, string> labels) =>
        Regex.Replace(text, @"\[\[(?:room:\d+|user:[a-f0-9]+)\]\]", match => labels.GetValueOrDefault(match.Value, match.Value));

    private static async Task<string[]> ReadDependenciesAsync(MigrationContext context, OperationsAnalyticsJob? report, CancellationToken ct)
    {
        if (report is null)
        {
            return [];
        }
        var path = new OperationsAnalyticsIndexStore(context.Paths).ReportInputPath(report);
        if (!File.Exists(path))
        {
            return [];
        }
        await using var stream = File.OpenRead(path);
        var input = await JsonSerializer.DeserializeAsync<OperationsAnalyticsReportInput>(stream, JsonFiles.Options, ct);
        return input?.Sources.Select(source => source.SessionId).Distinct(StringComparer.Ordinal).ToArray() ?? [];
    }

    public async Task VerifyAsync(MigrationContext context, CancellationToken cancellationToken)
    {
        var db = context.Database;
        if (await db.GetCollection<AiAnalysisJob>("ai_analysis_jobs").Find(OldJobs).AnyAsync(cancellationToken) ||
            await db.GetCollection<TranscodeWorker>("transcodeWorkers").Find(node => node.Kind == "AI").AnyAsync(cancellationToken))
        {
            throw new InvalidDataException("Some legacy Agent data remains pending.");
        }
    }
}
