using System.Security.Claims;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class AgentSharingEndpoints
{
    internal static void Map(RouteGroupBuilder links, RouteGroupBuilder conversations)
    {
        links.MapGet("", (HttpContext h, string token, string? before, AgentConversationStore store, CancellationToken ct) =>
            store.SharedPageAsync(User(h), token, before, ct));
        links.MapGet("/artifacts/{fileId}", async (HttpContext h, string token, string fileId, AgentConversationStore store, CancellationToken ct) =>
            FileResult(h, await store.OpenSharedAsync(User(h), token, fileId, ct)));
        links.MapPost("/join", (HttpContext h, string token, AgentConversationStore store, CancellationToken ct) =>
            store.JoinShareAsync(User(h), token, ct)).RequireAuthorization(UserPermissionNames.AGENT_USE);
        conversations.MapGet("/{id}/share-links", (HttpContext h, string id, AgentConversationStore store, CancellationToken ct) =>
            store.ShareLinksAsync(User(h), id, ct));
        conversations.MapPost("/{id}/share-links", (HttpContext h, string id, AgentShareLinkRequest body, AgentConversationStore store, CancellationToken ct) =>
            store.PublishShareLinkAsync(User(h), id, body.ThroughTurnId, body.AllowUnprivilegedView, body.ClientId, ct));
        conversations.MapDelete("/{id}/share-links/{shareId}", async (HttpContext h, string id, string shareId, AgentConversationStore store, CancellationToken ct) =>
        {
            await store.RevokeShareLinkAsync(User(h), id, shareId, ct);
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
