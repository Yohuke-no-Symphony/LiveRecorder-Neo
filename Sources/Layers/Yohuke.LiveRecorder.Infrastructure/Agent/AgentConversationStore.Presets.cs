using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    private const int MAX_PRESETS = 50;
    private IMongoCollection<AgentPromptPreferences> Preferences => db.Collection<AgentPromptPreferences>("agent_prompt_preferences");

    private async Task<AgentPromptPreferences> ReadPreferencesAsync(string owner, CancellationToken ct) =>
        await Preferences.Find(p => p.Id == owner).FirstOrDefaultAsync(ct) ?? new AgentPromptPreferences { Id = owner };

    private static string? RequestedPreset(JsonObject body)
    {
        if (!body.ContainsKey("presetId"))
        {
            throw Invalid();
        }
        return body["presetId"] is null ? null : Required(body, "presetId", 128);
    }

    private static AgentPromptPreset? ResolvePreset(AgentPromptPreferences owned, string? id) =>
        id is null ? null : owned.Items.Find(p => p.Id == id) ?? throw Missing();

    private Task SavePreferencesAsync(AgentPromptPreferences owned, CancellationToken ct) =>
        Preferences.ReplaceOneAsync(p => p.Id == owned.Id, owned, new ReplaceOptions { IsUpsert = true }, ct);

    private static object DirectoryView(AgentPromptPreferences owned) => new { owned.Items, owned.LastPresetId };

    /// <summary>列出登录账号的私有提示词及上次选择。</summary>
    public async Task<object> PresetsAsync(string owner, CancellationToken ct) => DirectoryView(await ReadPreferencesAsync(owner, ct));

    /// <summary>新建或更新当前账号的一份提示词。</summary>
    public async Task<object> SavePresetAsync(string owner, string? id, JsonObject body, CancellationToken ct)
    {
        var name = Required(body, "name", 80).Trim();
        var text = Required(body, "text", AgentSystemPrompt.MAX_LENGTH);
        await using var guard = await LockAsync(ct);
        var owned = await ReadPreferencesAsync(owner, ct);
        if (id is null)
        {
            if (owned.Items.Count >= MAX_PRESETS)
            {
                throw Invalid();
            }
            owned.Items.Add(new(Guid.NewGuid().ToString("N"), name, text));
        }
        else
        {
            var index = owned.Items.FindIndex(p => p.Id == id);
            if (index < 0)
            {
                throw Missing();
            }
            owned.Items[index] = new(id, name, text);
        }
        await SavePreferencesAsync(owned, ct);
        return DirectoryView(owned);
    }

    /// <summary>删除自己的预设，同时清除会话和账号里指向它的选择。</summary>
    public async Task<object> DeletePresetAsync(string owner, string id, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var owned = await ReadPreferencesAsync(owner, ct);
        if (owned.Items.RemoveAll(p => p.Id == id) == 0)
        {
            throw Missing();
        }
        if (owned.LastPresetId == id)
        {
            owned.LastPresetId = null;
        }
        await Conversations.UpdateManyAsync(c => c.OwnerId == owner && c.PresetId == id,
            Builders<AgentConversation>.Update.Unset(c => c.PresetId), cancellationToken: ct);
        await SavePreferencesAsync(owned, ct);
        return DirectoryView(owned);
    }

    /// <summary>记忆下次会话的选择，也可同时修改一个已有会话的后续回合。</summary>
    public async Task<object> ChoosePresetAsync(string owner, string? conversationId, JsonObject body, CancellationToken ct)
    {
        var id = RequestedPreset(body);
        await using var guard = await LockAsync(ct);
        var owned = await ReadPreferencesAsync(owner, ct);
        ResolvePreset(owned, id);
        var chat = conversationId is null ? null : await OwnedAsync(conversationId, owner, ct);
        await RememberPresetAsync(owned, chat, id, ct);
        return chat is null ? DirectoryView(owned) : chat;
    }

    private async Task RememberPresetAsync(AgentPromptPreferences owned, AgentConversation? chat, string? id, CancellationToken ct)
    {
        if (chat is not null && chat.PresetId != id)
        {
            await Conversations.UpdateOneAsync(c => c.Id == chat.Id && c.OwnerId == owned.Id,
                Builders<AgentConversation>.Update.Set(c => c.PresetId, id), cancellationToken: ct);
            chat.PresetId = id;
        }
        if (owned.LastPresetId != id)
        {
            owned.LastPresetId = id;
            await SavePreferencesAsync(owned, ct);
        }
    }
}
