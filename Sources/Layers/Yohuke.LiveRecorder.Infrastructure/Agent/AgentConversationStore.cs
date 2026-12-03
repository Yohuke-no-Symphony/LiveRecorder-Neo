using Yohuke.LiveRecorder.Infrastructure.AI;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Agent;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

/// <summary>管理独立会话、分支和固定节点的执行租约。</summary>
public sealed partial class AgentConversationStore(IMongoContext db, IAppPaths paths, AgentDataTools data, ISettingsStore settings, ISecretProtector protector)
{
    internal const string CATALOG_LOCK = "agent-catalog";
    private const int PAGE_SIZE = 40;
    private IMongoCollection<AgentConversation> Conversations => db.Collection<AgentConversation>("agent_conversations");
    private IMongoCollection<AgentTurn> Turns => db.Collection<AgentTurn>("agent_turns");
    private IMongoCollection<AgentArtifact> Artifacts => db.Collection<AgentArtifact>("agent_artifacts");
    private Task<FileStream> LockAsync(CancellationToken ct) => MediaJobExecutionLock.AcquireAsync(paths, CATALOG_LOCK, ct);
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static InfrastructureException Missing() => new(MessageCode.LIBRARY_FILE_NOT_FOUND, 404);
    private static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
    private static InfrastructureException Conflict() => new(MessageCode.AI_JOB_CONFLICT, 409);
    private static string Required(JsonObject body, string key, int max = 12000) =>
        body[key] is JsonValue item && item.TryGetValue<string>(out var value) && !string.IsNullOrWhiteSpace(value) && value.Length <= max
            ? value : throw Invalid();
    private static string Title(string text) => string.Concat(text.Trim().EnumerateRunes().Take(54).Select(rune => rune.ToString()));

    private async Task<AgentConversation> OwnedAsync(string id, string owner, CancellationToken ct)
    {
        var item = await Conversations.Find(c => c.Id == id && c.OwnerId == owner && !c.Deleted && !c.Initializing).FirstOrDefaultAsync(ct) ?? throw Missing();
        await data.RecheckSourcesAsync(owner, item.RequiredPermissions.Append(PermissionIds.AGENT_USE), item.SourceSessionIds, ct, item.RawArchiveSessionIds);
        return item;
    }

    /// <summary>列出对话允许使用的供应商、模型和思考强度。</summary>
    public async Task<object> ModelsAsync(CancellationToken ct)
    {
        var configuration = await settings.GetAsync(ct);
        var catalog = configuration.ModelProviders ?? AiProviderCatalogs.FromLegacy(configuration);
        var enabled = configuration.Agent.Enabled;
        var providers = catalog.Providers.Where(p => enabled && catalog.AgentProviderIds.Contains(p.Id)).Select(p => new
        {
            p.Id, p.Name, p.DefaultModel, p.Models
        }).ToArray();
        return new
        {
            defaultProviderId = enabled ? catalog.AgentDefaultProviderId : "",
            defaultModel = enabled ? AiProviderCatalogs.Effective(configuration, true).Model : "",
            defaultReasoningEffort = catalog.AgentDefaultReasoningEffort,
            providers,
            models = providers.SelectMany(p => p.Models.Select(m => m.Id)).Distinct(StringComparer.Ordinal).ToArray()
        };
    }

    private static AiSettings SelectModel(JsonObject body, ServerSettings configuration)
    {
        if (!configuration.Agent.Enabled)
        {
            throw new InfrastructureException(MessageCode.AI_DISABLED, 409);
        }
        return AiProviderCatalogs.Effective(configuration, true, body["providerId"] is null ? null : Required(body, "providerId", 80),
            body["model"] is null ? null : Required(body, "model", 200), body["reasoningEffort"] is null ? null : Required(body, "reasoningEffort", 20));
    }

    /// <summary>列出本账号按最近交互排序的会话。</summary>
    public async Task<object> ListAsync(string owner, string? before, CancellationToken ct)
    {
        var filter = Builders<AgentConversation>.Filter.Where(c => c.OwnerId == owner && !c.Deleted && !c.Initializing);
        if (before is not null)
        {
            var anchor = await Conversations.Find(c => c.OwnerId == owner && c.Id == before).FirstOrDefaultAsync(ct) ?? throw Missing();
            filter &= Builders<AgentConversation>.Filter.Lt(c => c.UpdatedAtUtc, anchor.UpdatedAtUtc) |
                Builders<AgentConversation>.Filter.Eq(c => c.UpdatedAtUtc, anchor.UpdatedAtUtc) & Builders<AgentConversation>.Filter.Lt(c => c.Id, anchor.Id);
        }
        var rows = await Conversations.Find(filter).SortByDescending(c => c.UpdatedAtUtc).ThenByDescending(c => c.Id).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var page = rows.Take(PAGE_SIZE).ToArray();
        var visible = await data.VisibleConversationsAsync(owner, page, ct);
        return new
        {
            items = page.Select(c => new { c.Id, title = visible.Contains(c.Id) ? c.Title : "", c.CreatedAtUtc,
                c.UpdatedAtUtc, accessRestricted = !visible.Contains(c.Id) }),
            nextBefore = rows.Count > PAGE_SIZE ? rows[PAGE_SIZE - 1].Id : null
        };
    }

    /// <summary>读取一页历史和已发布文件。</summary>
    public async Task<AgentConversationPage> PageAsync(string owner, string id, string? before, CancellationToken ct, string? watchTurnId = null)
    {
        var conversation = await OwnedAsync(id, owner, ct);
        var f = Builders<AgentTurn>.Filter;
        var filter = f.Where(t => t.ConversationId == id && t.OwnerId == owner && t.Kind == "chat");
        FilterDefinition<AgentTurn> EarlierThan(AgentTurn anchor) => f.Lt(t => t.CreatedAtUtc, anchor.CreatedAtUtc) |
            f.Eq(t => t.CreatedAtUtc, anchor.CreatedAtUtc) & f.Lt(t => t.Id, anchor.Id);
        if (before is not null)
        {
            var anchor = await Turns.Find(filter & f.Eq(t => t.Id, before)).FirstOrDefaultAsync(ct) ?? throw Missing();
            filter &= EarlierThan(anchor);
        }
        var rows = await Turns.Find(filter).SortByDescending(t => t.CreatedAtUtc).ThenByDescending(t => t.Id).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var page = rows.Take(PAGE_SIZE).ToList();
        var nextBefore = rows.Count > PAGE_SIZE ? page[^1].Id : null;
        if (before is null && nextBefore is not null && page.All(t => t.State != "AwaitingUserInput"))
        {
            var waiting = rows[PAGE_SIZE].State == "AwaitingUserInput" ? rows[PAGE_SIZE] :
                await Turns.Find(filter & EarlierThan(page[^1]) & f.Eq(t => t.State, "AwaitingUserInput")).FirstOrDefaultAsync(ct);
            if (waiting is not null)
            {
                page.Add(waiting);
            }
        }
        if (before is null && nextBefore is not null && !string.IsNullOrEmpty(watchTurnId) && page.All(t => t.Id != watchTurnId))
        {
            var watched = rows[PAGE_SIZE].Id == watchTurnId ? rows[PAGE_SIZE] :
                await Turns.Find(filter & f.Eq(t => t.Id, watchTurnId)).FirstOrDefaultAsync(ct);
            if (watched is not null)
            {
                page.Add(watched);
            }
        }
        foreach (var turn in page)
        {
            turn.Error = turn.Error switch
            {
                "Incomplete model stream: length" => "AI_OUTPUT_LIMIT_REACHED",
                "AI HTTP 401" => "AI_HTTP_401",
                "AI HTTP 403" => "AI_HTTP_403",
                _ => turn.Error
            };
        }
        var artifacts = await Artifacts.Find(a => a.ConversationId == id && a.OwnerId == owner).SortBy(a => a.CreatedAtUtc).ToListAsync(ct);
        var ordered = page.OrderBy(t => t.CreatedAtUtc).ThenBy(t => t.Id, StringComparer.Ordinal).ToArray();
        return new(conversation, ordered, artifacts, nextBefore);
    }

    /// <summary>创建空会话，第一次提问时按问题命名。</summary>
    public async Task<AgentConversation> CreateAsync(string owner, JsonObject body, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var conversation = new AgentConversation { OwnerId = owner, RawArchiveSessionIds = [], TitleState = "Pending", Title = Title(body["title"]?.ToString() ?? "") };
        if (body.ContainsKey("clientId"))
        {
            conversation.Id = Hash(JsonSerializer.Serialize(new[] { "create", owner, Required(body, "clientId", 128) }));
            if (await Conversations.Find(c => c.Id == conversation.Id).AnyAsync(ct))
            {
                return await OwnedAsync(conversation.Id, owner, ct);
            }
        }
        var preferences = await ReadPreferencesAsync(owner, ct);
        conversation.PresetId = body.ContainsKey("presetId") ? ResolvePreset(preferences, RequestedPreset(body))?.Id : preferences.LastPresetId;
        await Conversations.InsertOneAsync(conversation, cancellationToken: ct);
        await RememberPresetAsync(preferences, null, conversation.PresetId, ct);
        return conversation;
    }

    /// <summary>通过旧回合解析独立会话地址。</summary>
    public async Task<object> LookupAsync(string owner, string turnId, CancellationToken ct)
    {
        var turn = await Turns.Find(t => t.Id == turnId && t.OwnerId == owner).FirstOrDefaultAsync(ct) ?? throw Missing();
        await OwnedAsync(turn.ConversationId, owner, ct);
        return new
        {
            turn.ConversationId,
            turnId
        };
    }

    private async Task<AgentMentionedText> ModelTextAsync(string owner, string text, JsonObject body, CancellationToken ct)
    {
        if (body["mentions"] is null || body["mentions"] is JsonArray { Count: 0 })
        {
            return new(text, [], [], [], []);
        }
        if (body["mentions"] is not JsonArray refs)
        {
            throw Invalid();
        }
        var mentions = new OperationsQuestionMention[refs.Count];
        var end = 0;
        for (var i = 0; i < refs.Count; i++)
        {
            if (refs[i] is not JsonObject entry || entry["start"] is not JsonValue startValue || !startValue.TryGetValue<int>(out var start) ||
                entry["length"] is not JsonValue lengthValue || !lengthValue.TryGetValue<int>(out var length) ||
                start < end || length < 2 || start > text.Length - length || text[start] != '@' ||
                entry["kind"] is not JsonValue kindValue || !kindValue.TryGetValue<string>(out var kind) ||
                kind is not ("room" or "user" or "session" or "report"))
            {
                throw Invalid();
            }
            var person = kind is "room" or "user";
            var id = Required(entry, "id", person ? 24 : 2048);
            if (person && !id.All(char.IsAsciiDigit))
            {
                throw Invalid();
            }
            mentions[i] = new(kind, id, start, length);
            end = start + length;
        }
        return await data.BindAsync(owner, text, mentions, ct);
    }

    private async Task BindSourcesAsync(AgentConversation conversation, AgentMentionedText input, CancellationToken ct)
    {
        if (input.Permissions.Length == 0)
        {
            return;
        }
        await data.RecheckSourcesAsync(conversation.OwnerId, input.Permissions, input.SessionIds, ct, input.RawArchiveSessionIds);
        await Conversations.UpdateOneAsync(c => c.Id == conversation.Id && c.OwnerId == conversation.OwnerId && !c.Deleted,
            Builders<AgentConversation>.Update.AddToSetEach(c => c.RequiredPermissions, input.Permissions)
                .AddToSetEach(c => c.SourceSessionIds, input.SessionIds)
                .Set(c => c.RawArchiveSessionIds, AgentDataTools.ArchiveDependencies(conversation.RawArchiveSessionIds,
                    conversation.RequiredPermissions, conversation.SourceSessionIds).Union(input.RawArchiveSessionIds).ToArray()), cancellationToken: ct);
    }

    /// <summary>幂等提交回合，按会话顺序执行。</summary>
    public async Task<AgentTurn> SendAsync(string owner, string id, JsonObject body, CancellationToken ct)
    {
        var question = await ModelTextAsync(owner, Required(body, "question"), body, ct);
        await using var guard = await LockAsync(ct);
        return await EnqueueAsync(await OwnedAsync(id, owner, ct), body, question, ct);
    }

    private async Task<AgentTurn> EnqueueAsync(AgentConversation conversation, JsonObject body, AgentMentionedText question, CancellationToken ct,
        AiSettings? snapshot = null)
    {
        var text = Required(body, "question");
        var id = Hash(conversation.Id + ":" + Required(body, "clientId", 128));
        var requestedModel = body["model"] is null ? null : Required(body, "model", 200);
        var turn = await Turns.Find(t => t.Id == id).FirstOrDefaultAsync(ct);
        if (turn is not null)
        {
            return turn.ModelQuestion == question.Text &&
                turn.Mentions.Select(item => (item.Start, item.Length)).SequenceEqual(question.Mentions.Select(item => (item.Start, item.Length))) &&
                (requestedModel == null || requestedModel == turn.Model) &&
                (!body.ContainsKey("presetId") || RequestedPreset(body) == turn.PromptPresetId) &&
                (body["providerId"] is null || body["providerId"]!.ToString() == turn.ProviderId) &&
                (body["reasoningEffort"] is null || body["reasoningEffort"]!.ToString() == turn.ReasoningEffort) ? turn : throw Conflict();
        }
        turn = new()
        {
            Id = id,
            ConversationId = conversation.Id,
            OwnerId = conversation.OwnerId,
            Question = text,
            ModelQuestion = question.Text,
            ScopeTracked = true,
            RequiredPermissions = question.Permissions,
            SourceSessionIds = question.SessionIds,
            RawArchiveSessionIds = question.RawArchiveSessionIds,
            Mentions = question.Mentions
        };
        var configuration = await settings.GetAsync(ct);
        snapshot ??= SelectModel(body, configuration);
        var changesSelection = body.ContainsKey("presetId");
        var idToUse = changesSelection ? RequestedPreset(body) : conversation.PresetId;
        var preferences = changesSelection || idToUse is not null ? await ReadPreferencesAsync(conversation.OwnerId, ct) : null;
        var preset = preferences is null ? null : ResolvePreset(preferences, idToUse);
        var global = string.IsNullOrWhiteSpace(configuration.AgentSystemPrompt) ? AgentSystemPrompt.DEFAULT : configuration.AgentSystemPrompt;
        turn.SystemPromptSnapshot = preset is null ? global : global + "\n\n" + preset.Text;
        turn.PromptPresetId = preset?.Id;
        turn.ProviderId = snapshot.ProviderId;
        turn.Model = snapshot.Model;
        turn.ReasoningEffort = snapshot.ReasoningEffort;
        turn.ModelSnapshot = snapshot;
        await BindSourcesAsync(conversation, question, ct);
        var previous = await Turns.Find(t => t.ConversationId == conversation.Id).SortByDescending(t => t.CreatedAtUtc)
            .Project(t => t.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (turn.CreatedAtUtc < previous.AddMilliseconds(1))
        {
            turn.CreatedAtUtc = previous.AddMilliseconds(1);
        }
        if (changesSelection)
        {
            await RememberPresetAsync(preferences!, conversation, idToUse, ct);
        }
        await Turns.InsertOneAsync(turn, cancellationToken: ct);
        await Conversations.UpdateOneAsync(c => c.Id == conversation.Id, Builders<AgentConversation>.Update
            .Set(c => c.UpdatedAtUtc, DateTime.UtcNow).Set(c => c.Title, conversation.Title.Length == 0 ? Title(text) : conversation.Title), cancellationToken: ct);
        return turn;
    }

    /// <summary>从选中回合的文件和消息版本创建一个独立分支。</summary>
    public async Task<AgentConversation> ForkAsync(string owner, string id, JsonObject body, CancellationToken ct)
    {
        var mode = Required(body, "mode");
        if (mode is not ("fork" or "edit" or "redo"))
        {
            throw Invalid();
        }
        var turnId = Required(body, "turnId", 100);
        var source = await Turns.Find(t => t.Id == turnId && t.ConversationId == id && t.OwnerId == owner && t.Kind == "chat")
            .FirstOrDefaultAsync(ct) ?? throw Missing();
        var next = (JsonObject)body.DeepClone();
        if (mode is "edit" or "redo" && next["providerId"] is null && source.ProviderId.Length > 0)
        {
            next["providerId"] = source.ProviderId;
        }
        if (mode is "edit" or "redo" && next["providerId"]?.ToString() == source.ProviderId && next["model"] is null && source.Model.Length > 0)
        {
            next["model"] = source.Model;
            next["reasoningEffort"] ??= source.ReasoningEffort;
        }
        if (mode == "redo")
        {
            if (next["providerId"] is null && next["model"] is null && source.Model.Length > 0)
            {
                next["model"] = source.Model;
            }
            next["question"] = source.Question;
            next["mentions"] = JsonSerializer.SerializeToNode(source.Mentions, JsonFiles.Options);
        }
        var question = mode == "fork" ? null : await ModelTextAsync(owner, Required(next, "question"), next, ct);
        await using var guard = await LockAsync(ct);
        var parent = await OwnedAsync(id, owner, ct);
        var key = Hash(JsonSerializer.Serialize(new { mode, turnId, question = question?.Text, model = next["model"]?.ToString() }));
        if (mode != "fork" && (body["providerId"] is not null || body["reasoningEffort"] is not null))
        {
            key = Hash(JsonSerializer.Serialize(new { key, providerId = next["providerId"]?.ToString(), effort = next["reasoningEffort"]?.ToString() }));
        }
        if (body.ContainsKey("presetId"))
        {
            key = Hash(JsonSerializer.Serialize(new { key, presetId = RequestedPreset(body) }));
        }
        var targetId = Hash(id + ":fork:" + Required(body, "clientId", 128));
        var branch = await Conversations.Find(c => c.Id == targetId).FirstOrDefaultAsync(ct);
        if (branch is not null && (branch.Deleted || branch.ForkKey != key))
        {
            throw Conflict();
        }
        if (branch is { Initializing: false })
        {
            if (question is not null)
            {
                await EnqueueAsync(branch, next, question, ct);
            }
            return branch;
        }
        var history = await Turns.Find(t => t.ConversationId == id && t.Kind == "chat" && t.CreatedAtUtc <= source.CreatedAtUtc)
            .SortBy(t => t.CreatedAtUtc).ThenBy(t => t.Id).ToListAsync(ct);
        var count = history.FindIndex(t => t.Id == turnId) + (mode == "fork" ? 1 : 0);
        var prefix = history.Take(count).ToArray();
        if (prefix.Any(t => ActiveStates.Contains(t.State)))
        {
            throw Conflict();
        }
        var last = prefix.LastOrDefault(t => t.State == "Completed" && !t.SharedCopy && (t.LegacyJson is null || t.ResumeCount > 0));
        AiSettings? snapshot = null;
        if (branch is null)
        {
            if (question is not null)
            {
                snapshot = SelectModel(next, await settings.GetAsync(ct));
            }
            var selected = body.ContainsKey("presetId") ? ResolvePreset(await ReadPreferencesAsync(owner, ct), RequestedPreset(body))?.Id : parent.PresetId;
            branch = new()
            {
                Id = targetId,
                OwnerId = owner,
                Title = parent.Title,
                ParentId = id,
                PresetId = selected,
                BaseTurnId = last?.SourceTurnId ?? last?.Id,
                BaseWorkspaceId = last?.SourceWorkspaceId ?? last?.ConversationId,
                SourceWorkspaceIds = prefix.Where(t => t.State == "Completed" && !t.SharedCopy && (t.LegacyJson is null || t.ResumeCount > 0))
                    .Select(t => t.SourceWorkspaceId ?? t.ConversationId).Distinct().ToArray(),
                WorkerId = parent.WorkerId,
                ForkKey = key,
                Initializing = true,
                RequiredPermissions = parent.RequiredPermissions,
                SourceSessionIds = parent.SourceSessionIds, RawArchiveSessionIds = parent.RawArchiveSessionIds
            };
            await Conversations.InsertOneAsync(branch, cancellationToken: ct);
        }
        foreach (var old in prefix)
        {
            var oldId = old.Id;
            old.SourceTurnId ??= oldId;
            old.SourceWorkspaceId ??= old.ConversationId;
            old.Id = Hash(targetId + ":" + oldId);
            old.ConversationId = targetId;
            old.LeaseHash = null;
            old.LeaseUntilUtc = null;
            await Turns.ReplaceOneAsync(t => t.Id == old.Id, old, new ReplaceOptions { IsUpsert = true }, ct);
            foreach (var artifact in await Artifacts.Find(a => a.ConversationId == id && a.TurnId == oldId).ToListAsync(ct))
            {
                artifact.Id = Hash(targetId + ":" + artifact.Id);
                artifact.ConversationId = targetId;
                artifact.TurnId = old.Id;
                await Artifacts.ReplaceOneAsync(a => a.Id == artifact.Id, artifact, new ReplaceOptions { IsUpsert = true }, ct);
            }
        }
        if (question is not null)
        {
            await EnqueueAsync(branch, next, question, ct, snapshot);
        }
        else if (body.ContainsKey("presetId"))
        {
            await RememberPresetAsync(await ReadPreferencesAsync(owner, ct), null, branch.PresetId, ct);
        }
        branch.Initializing = false;
        await Conversations.UpdateOneAsync(c => c.Id == targetId, Builders<AgentConversation>.Update.Set(c => c.Initializing, false), cancellationToken: ct);
        return branch;
    }
}
