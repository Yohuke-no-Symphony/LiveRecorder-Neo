using System.Security.Claims;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class AgentSharingEndpoints
{
    internal static void Map(RouteGroupBuilder api, RouteGroupBuilder conversations)
    {
        api.MapGet("/recipients", (HttpContext h, string? q, AgentConversationStore store, CancellationToken ct) =>
            store.RecipientsAsync(User(h), q, ct));
        api.MapGet("/shares", (HttpContext h, string? before, AgentConversationStore store, CancellationToken ct) =>
            store.ReceivedSharesAsync(User(h), before, ct));
        api.MapGet("/shares/{id}", (HttpContext h, string id, string? before, AgentConversationStore store, CancellationToken ct) =>
            store.SharedPageAsync(User(h), id, before, ct));
        api.MapPost("/shares/{id}/fork", (HttpContext h, string id, JsonObject body, AgentConversationStore store, CancellationToken ct) =>
            store.ForkShareAsync(User(h), id, Value(body, "revision"), Value(body, "clientId"), ct));
        api.MapGet("/shares/{id}/artifacts/{fileId}", async (HttpContext h, string id, string fileId, AgentConversationStore store, CancellationToken ct) =>
            FileResult(h, await store.OpenSharedAsync(User(h), id, fileId, ct)));
        conversations.MapGet("/{id}/shares", (HttpContext h, string id, AgentConversationStore store, CancellationToken ct) =>
            store.ManagedSharesAsync(User(h), id, ct));
        conversations.MapPut("/{id}/shares/{recipient}", async (HttpContext h, string id, string recipient, JsonObject body, AgentConversationStore store, CancellationToken ct) =>
        {
            await store.PublishShareAsync(User(h), id, recipient, Value(body, "throughTurnId"), ct);
            return Results.NoContent();
        });
        conversations.MapDelete("/{id}/shares/{recipient}", async (HttpContext h, string id, string recipient, AgentConversationStore store, CancellationToken ct) =>
        {
            await store.RevokeShareAsync(User(h), id, recipient, ct);
            return Results.NoContent();
        });
        conversations.MapPut("/{id}/title", (HttpContext h, string id, JsonObject body, AgentConversationStore store, CancellationToken ct) =>
            store.RenameAsync(User(h), id, Value(body, "title"), ct));
    }

    internal static IResult FileResult(HttpContext h, (AgentArtifact Metadata, Stream Content) file)
    {
        h.Response.Headers.CacheControl = "private, no-store";
        h.Response.Headers.XContentTypeOptions = "nosniff";
        h.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        var download = file.Metadata.ContentType == AgentArtifact.HTML_CONTENT_TYPE || h.Request.Query.ContainsKey("download");
        return Results.Stream(file.Content, file.Metadata.ContentType, download ? file.Metadata.Name : null);
    }

    private static string User(HttpContext h) => h.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static string Value(JsonObject body, string name) =>
        body[name] is JsonValue node && node.TryGetValue<string>(out var value) && !string.IsNullOrWhiteSpace(value) && value.Length <= 256
            ? value : throw new BadHttpRequestException("Invalid " + name);
}
