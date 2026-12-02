using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    private static readonly string[] ActiveStates = ["Queued", "Running", "AwaitingApproval", "AwaitingUserInput"];

    private Task SaveAsync(AgentTurn turn, CancellationToken ct)
    {
        turn.UpdatedAtUtc = DateTime.UtcNow;
        return Turns.ReplaceOneAsync(t => t.Id == turn.Id, turn, cancellationToken: ct);
    }

    /// <summary>引导、停止或继续本会话的执行。</summary>
    public async Task<AgentTurn> ControlAsync(string owner, string id, string turnId, string command, JsonObject body, CancellationToken ct)
    {
        var guidance = command == "steer" ? await ModelTextAsync(owner, Required(body, "text"), body, ct) : null;
        await using var guard = await LockAsync(ct);
        var conversation = await OwnedAsync(id, owner, ct);
        var turn = await Turns.Find(t => t.ConversationId == id && t.Id == turnId && t.OwnerId == owner && t.Kind == "chat").FirstOrDefaultAsync(ct) ?? throw Missing();
        switch (command)
        {
            case "steer" when turn.State is "Queued" or "Running" or "AwaitingApproval":
                var text = Required(body, "text");
                await BindSourcesAsync(conversation, guidance!, ct);
                while (turn.GuidanceActivityCounts.Count < turn.Guidance.Count)
                {
                    turn.GuidanceActivityCounts.Add(-1);
                }
                turn.GuidanceActivityCounts.Add(turn.Activities.Count);
                turn.GuidanceOffsets.Add(turn.Draft.Length);
                while (turn.GuidanceMentions.Count < turn.Guidance.Count)
                {
                    turn.GuidanceMentions.Add([]);
                }
                turn.GuidanceMentions.Add(guidance!.Mentions);
                turn.RequiredPermissions = turn.RequiredPermissions.Union(guidance!.Permissions).ToArray();
                turn.SourceSessionIds = turn.SourceSessionIds.Union(guidance.SessionIds).ToArray();
                turn.Guidance.Add(text);
                turn.ModelGuidance.Add(guidance!.Text);
                break;
            case "stop" when ActiveStates.Contains(turn.State):
                turn.CancelRequested = true;
                turn.LeaseHash = null;
                turn.LeaseUntilUtc = null;
                turn.State = "Stopped";
                foreach (var a in turn.Activities.Where(a => a.State is "AwaitingApproval" or "Approved"))
                {
                    a.State = "Declined";
                }
                foreach (var activity in turn.Activities.Where(a => a.State == "AwaitingUserInput"))
                {
                    var input = activity.UserInput!;
                    activity.UserInput = input with { Answer = new("cancelled") };
                    activity.State = "Cancelled";
                }
                break;
            case "continue" when !turn.SharedCopy && turn.State is ("Stopped" or "Interrupted" or "Failed"):
                if (turn.LeaseUntilUtc > DateTime.UtcNow || await Turns.Find(t => t.ConversationId == id &&
                    t.CreatedAtUtc > turn.CreatedAtUtc && t.Kind == "chat").AnyAsync(ct))
                {
                    throw Conflict();
                }
                turn.CancelRequested = false;
                turn.State = "Queued";
                turn.ResumeCount++;
                turn.Error = null;
                break;
            default:
                throw Conflict();
        }
        await SaveAsync(turn, ct);
        return turn;
    }

    /// <summary>对一条已持久化的写入请求作出明确决策。</summary>
    public async Task<AgentTurn> ApproveAsync(string owner, string id, string turnId, string actionId, bool approved, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        await OwnedAsync(id, owner, ct);
        var turn = await Turns.Find(t => t.ConversationId == id && t.Id == turnId && t.OwnerId == owner).FirstOrDefaultAsync(ct) ?? throw Missing();
        var activity = turn.Activities.SingleOrDefault(a => a.Id == actionId) ?? throw Missing();
        if (activity.State == (approved ? "Approved" : "Declined"))
        {
            return turn;
        }
        if (activity.State != "AwaitingApproval" || turn.State != "AwaitingApproval")
        {
            throw Conflict();
        }
        if (approved)
        {
            await data.RequireAsync(owner, AgentDataTools.PermissionsFor(activity.Name), ct);
        }
        activity.State = approved ? "Approved" : "Declined";
        turn.State = turn.LeaseUntilUtc > DateTime.UtcNow ? "Running" : "Queued";
        await SaveAsync(turn, ct);
        return turn;
    }

    /// <summary>分配本节点可运行的最早回合或延迟清理。</summary>
    public async Task<object?> PollAsync(string workerId, int executionVersion, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var interruptedDeletion = await Conversations.Find(c => c.Deleted && !c.CatalogCleaned).FirstOrDefaultAsync(ct);
        if (interruptedDeletion is not null)
        {
            await PurgeAsync(interruptedDeletion, ct);
        }
        var now = DateTime.UtcNow;
        await Turns.UpdateManyAsync(t => t.State == "Running" && t.LeaseUntilUtc < now,
            Builders<AgentTurn>.Update.Set(t => t.State, "Queued").Set(t => t.LeaseHash, null), cancellationToken: ct);
        var config = (await settings.GetAsync(ct)).Agent;
        var slots = config.Enabled && await Turns.CountDocumentsAsync(t => t.Kind == "chat" && t.State == "Running",
            cancellationToken: ct) < config.MaxConcurrentJobs;
        var supportsPrompts = executionVersion >= AgentExecutionProtocol.FROZEN_PROMPTS_VERSION;
        using var cursor = await Turns.Find(t => (slots || t.Kind == "cleanup") && (supportsPrompts || t.SystemPromptSnapshot == null) && t.State == "Queued" && (t.LeaseUntilUtc == null || t.LeaseUntilUtc <= now))
            .SortBy(t => t.CreatedAtUtc).ThenBy(t => t.Id).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var turn in cursor.Current)
            {
                var conversation = await Conversations.Find(c => c.Id == turn.ConversationId && !c.Initializing).FirstOrDefaultAsync(ct);
                if (conversation is null || conversation.Deleted != (turn.Kind == "cleanup") ||
                    conversation.WorkerId is not null && conversation.WorkerId != workerId)
                {
                    continue;
                }
                if (await Turns.Find(t => t.ConversationId == conversation.Id && t.Id != turn.Id &&
                    (t.State == "Running" || t.State == "AwaitingApproval" || t.State == "AwaitingUserInput" || t.LeaseUntilUtc > now)).AnyAsync(ct))
                {
                    continue;
                }
                if (turn.Kind == "cleanup" && await Conversations.Find(c => !c.Deleted && (c.BaseWorkspaceId == conversation.Id || c.SourceWorkspaceIds.Contains(conversation.Id))).AnyAsync(ct))
                {
                    continue;
                }
                if (conversation.WorkerId is null)
                {
                    conversation.WorkerId = workerId;
                    await Conversations.UpdateOneAsync(c => c.Id == conversation.Id, Builders<AgentConversation>.Update.Set(c => c.WorkerId, workerId), cancellationToken: ct);
                }
                var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                turn.LeaseHash = Hash(token);
                turn.LeaseUntilUtc = now.AddSeconds(60);
                turn.Attempt++;
                turn.State = "Running";
                await SaveAsync(turn, ct);
                return new
                {
                    jobId = turn.Id,
                    turn.Attempt,
                    lease = token,
                    turn.ConversationId,
                    workspaceId = conversation.Id,
                    baseWorkspaceId = conversation.BaseWorkspaceId,
                    conversation.BaseTurnId,
                    turnId = turn.Id,
                    turn.Kind
                };
            }
        }
        return null;
    }

    private async Task<(AgentTurn Turn, AgentConversation Chat)> LeaseAsync(string worker, string id, int attempt, string token, CancellationToken ct)
    {
        var turn = await Turns.Find(t => t.Id == id && t.Attempt == attempt).FirstOrDefaultAsync(ct);
        if (turn is null || string.IsNullOrEmpty(token) || turn.LeaseHash != Hash(token) || turn.LeaseUntilUtc <= DateTime.UtcNow)
        {
            throw Conflict();
        }
        var chat = await Conversations.Find(c => c.Id == turn.ConversationId && c.WorkerId == worker).FirstOrDefaultAsync(ct) ?? throw Conflict();
        return (turn, chat);
    }

    /// <summary>延长执行租约并报告取消意图。</summary>
    public async Task<object> HeartbeatAsync(string worker, string id, int attempt, string token, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        if (await Conversations.Find(TitleLease(worker, id, token)).AnyAsync(ct))
        {
            return new { cancelRequested = false };
        }
        var (turn, chat) = await LeaseAsync(worker, id, attempt, token, ct);
        var cancel = turn.CancelRequested || chat.Deleted && turn.Kind != "cleanup";
        if (!cancel)
        {
            await Turns.UpdateOneAsync(t => t.Id == id, Builders<AgentTurn>.Update.Set(t => t.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(60)), cancellationToken: ct);
        }
        return new
        {
            cancelRequested = cancel
        };
    }

    /// <summary>提供当前回合的模型配置、授权工具和对话上下文。</summary>
    public async Task<object> InputAsync(string worker, string id, int attempt, string token, int executionVersion, CancellationToken ct)
    {
        var (turn, chat) = await LeaseAsync(worker, id, attempt, token, ct);
        if (chat.Deleted || turn.State != "Running" || turn.SystemPromptSnapshot is not null && executionVersion < AgentExecutionProtocol.FROZEN_PROMPTS_VERSION)
        {
            throw Conflict();
        }
        await OwnedAsync(chat.Id, chat.OwnerId, ct);
        var config = await settings.GetAsync(ct);
        if (!config.Agent.Enabled)
        {
            throw Conflict();
        }
        var model = turn.ModelSnapshot ?? AiProviderCatalogs.Effective(config, true, model: string.IsNullOrEmpty(turn.Model) ? null : turn.Model);
        var definitions = new JsonArray(UserInputTool.DeepClone());
        var authorized = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in AgentDataTools.Describe())
        {
            var name = tool!["function"]!["name"]!.ToString();
            try
            {
                await data.RequireAsync(chat.OwnerId, AgentDataTools.PermissionsFor(name), ct);
            }
            catch (Application.InfrastructureException ex) when (ex.StatusCode is 401 or 403)
            {
                continue;
            }
            authorized.Add(name);
            definitions.Add(tool.DeepClone());
        }
        var past = await Turns.Find(t => t.ConversationId == chat.Id && t.Kind == "chat" && t.Id != id && t.CreatedAtUtc <= turn.CreatedAtUtc &&
            (t.State == "Completed" || t.State == "Interrupted" || t.State == "Stopped")).SortByDescending(t => t.CreatedAtUtc).ThenByDescending(t => t.Id).Limit(40).ToListAsync(ct);
        return new
        {
            imports = await Artifacts.Find(a => a.ConversationId == chat.Id && a.Imported).Project(a => new { a.Id, a.Name, digest = a.Sha256 }).ToListAsync(ct),
            playbackUrls = await PriorPlaybackUrlsAsync(past, authorized, ct),
            question = AgentModelMessage.Question(turn),
            titleQuestion = turn.Mentions.Length > 0 ? turn.Question : null,
            asOfUtc = turn.CreatedAtUtc,
            timeZone = config.TimeZone,
            turn.ResumeCount,
            guidance = AgentModelMessage.Guidance(turn),
            initialDraft = turn.Draft,
            requiresJournal = turn.Activities.Any(a => a.UserInput is not null),
            migrated = turn.LegacyJson is not null,
            history = past.AsEnumerable().Reverse().Select(t => new
            {
                question = AgentModelMessage.Question(t),
                asOfUtc = t.CreatedAtUtc,
                operatorUpdates = AgentModelMessage.Guidance(t),
                answer = t.Draft,
                userInputs = t.Activities.Where(a => a.UserInput is not null).Select(a => a.UserInput!.ToTranscript()),
                evidence = t.Activities.Where(a => !t.SharedCopy && a.State == "Completed" && authorized.Contains(a.Name))
                    .TakeLast(8).Select(a => new { tool = a.Name, query = a.Arguments, cacheFile = $"cache/{t.SourceTurnId ?? t.Id}/{a.Id}.json" })
            }),
            systemPrompt = turn.SystemPromptSnapshot ?? AgentSystemPrompt.DEFAULT,
            settings = AiSettingsSecrets.Redact(model),
            allowNonThinkingRecovery = AiProviderCatalogs.AllowsNonThinkingRecovery(config, model),
            apiKey = string.IsNullOrEmpty(model.ApiKey) ? "" : protector.Unprotect(model.ApiKey),
            tools = definitions
        };
    }

    /// <summary>保存完整正文前缀或提交回合状态，拒绝过期节点。</summary>
    public async Task<object> ProgressAsync(string worker, string id, int attempt, string token, JsonObject body, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var (turn, chat) = await LeaseAsync(worker, id, attempt, token, ct);
        var finish = body["state"]?.ToString();
        if (finish is not (null or "Completed" or "Interrupted" or "Failed" or "Stopped" or "AwaitingApproval"))
        {
            throw Invalid();
        }
        if (body["compactionCount"] is JsonValue compactions && compactions.TryGetValue<int>(out var total) && total > turn.CompactionCount)
        {
            turn.CompactionCount = total;
        }
        if (body["draft"] is JsonValue draft && draft.TryGetValue<string>(out var text) && text.Length <= 131072 && text.StartsWith(turn.Draft, StringComparison.Ordinal))
        {
            turn.Draft = text;
        }
        var guidance = AgentModelMessage.Guidance(turn);
        if (finish == "Completed" && body["guidanceCount"] is JsonValue count && count.GetValue<int>() < guidance.Length)
        {
            finish = null;
        }
        if (finish is not null)
        {
            if (finish == "AwaitingApproval" && turn.Activities.All(a => a.State != "AwaitingApproval"))
            {
                finish = "Queued";
            }
            turn.State = turn.CancelRequested ? "Stopped" : finish;
            turn.Error = body["error"]?.ToString();
            turn.LeaseHash = null;
            turn.LeaseUntilUtc = null;
            if (turn.Kind == "cleanup" && turn.State == "Completed")
            {
                await Conversations.UpdateOneAsync(c => c.Id == chat.Id, Builders<AgentConversation>.Update.Set(c => c.WorkspaceCleaned, true), cancellationToken: ct);
            }
        }
        await SaveAsync(turn, ct);
        var generateTitle = turn.Kind == "chat" && turn.State == "Completed" && chat.TitleState == "Pending" &&
            await ClaimTitleAsync(chat.Id, id, token, ct);
        return new
        {
            generateTitle,
            turn.State,
            guidance,
            cancelRequested = turn.CancelRequested
        };
    }
}
