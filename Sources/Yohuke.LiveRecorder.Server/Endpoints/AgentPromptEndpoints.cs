using System.Security.Claims;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class AgentPromptEndpoints
{
    internal static void MapSettings(RouteGroupBuilder admin)
    {
        admin.MapGet("/agent-prompt", async (ISettingsStore store, CancellationToken ct) => View(await store.GetAsync(ct)));
        admin.MapPut("/agent-prompt", async (JsonObject body, ISettingsStore store, CancellationToken ct) =>
        {
            if (body["text"] is not JsonValue item || !item.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text) || text.Length > AgentSystemPrompt.MAX_LENGTH)
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
            return await SaveAsync(store, text, ct);
        });
        admin.MapPost("/agent-prompt/reset", (ISettingsStore store, CancellationToken ct) => SaveAsync(store, AgentSystemPrompt.DEFAULT, ct));
    }

    internal static void MapPresets(RouteGroupBuilder api, RouteGroupBuilder conversations)
    {
        api.MapGet("/presets/template", async (ISettingsStore store, CancellationToken ct) =>
            new { text = (await store.GetAsync(ct)).AgentSystemPrompt });
        api.MapGet("/presets", (HttpContext h, AgentConversationStore s, CancellationToken ct) => s.PresetsAsync(Owner(h), ct));
        api.MapPost("/presets", (HttpContext h, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.SavePresetAsync(Owner(h), null, body, ct));
        api.MapPut("/presets/{id}", (HttpContext h, string id, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.SavePresetAsync(Owner(h), id, body, ct));
        api.MapDelete("/presets/{id}", (HttpContext h, string id, AgentConversationStore s, CancellationToken ct) => s.DeletePresetAsync(Owner(h), id, ct));
        api.MapPut("/presets/selection", (HttpContext h, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.ChoosePresetAsync(Owner(h), null, body, ct));
        conversations.MapPut("/{id}/preset", (HttpContext h, string id, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.ChoosePresetAsync(Owner(h), id, body, ct));
    }

    private static string Owner(HttpContext h) => h.User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    private static object View(ServerSettings saved) => new { text = saved.AgentSystemPrompt, defaultText = AgentSystemPrompt.DEFAULT };

    private static async Task<object> SaveAsync(ISettingsStore store, string text, CancellationToken ct) => View(await store.UpdateAsync(s =>
    {
        s.AgentSystemPrompt = text;
        return s;
    }, ct));
}
