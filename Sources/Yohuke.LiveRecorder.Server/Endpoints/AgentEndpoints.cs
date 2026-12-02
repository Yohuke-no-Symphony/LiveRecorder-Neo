using System.Globalization;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Auth;
using Yohuke.LiveRecorder.Server.Transcoding;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class AgentEndpoints
{
    internal static void MapAgentEndpoints(this WebApplication app)
    {
        var authenticated = app.MapGroup("/api/agent").RequireAuthorization();
        authenticated.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        var api = authenticated.MapGroup("").RequireAuthorization(UserPermissionNames.AGENT_USE);
        api.MapGet("/models", (AgentConversationStore store, CancellationToken ct) => store.ModelsAsync(ct));
        api.MapGet("/mentions", (HttpContext h, string? q, string? kind, AgentDataTools service, CancellationToken ct) =>
            service.MentionsAsync(Owner(h), q, ct, kind));
        api.MapGet("/legacy/{turnId}", (HttpContext h, string turnId, AgentConversationStore s, CancellationToken ct) => s.LookupAsync(Owner(h), turnId, ct));
        var conversations = api.MapGroup("/conversations");
        AgentSharingEndpoints.Map(authenticated.MapGroup("/share-links/{token}"), conversations);
        AgentPromptEndpoints.MapPresets(api, conversations);
        conversations.MapGet("", (HttpContext h, string? before, AgentConversationStore s, CancellationToken ct) => s.ListAsync(Owner(h), before, ct));
        conversations.MapPost("", (HttpContext h, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.CreateAsync(Owner(h), body, ct));
        conversations.MapGet("/{id}", (HttpContext h, string id, string? before, AgentConversationStore s, CancellationToken ct) => s.PageAsync(Owner(h), id, before, ct));
        conversations.MapDelete("/{id}", async (HttpContext h, string id, AgentConversationStore s, CancellationToken ct) =>
        {
            await s.DeleteAsync(Owner(h), id, ct);
            return Results.NoContent();
        });
        conversations.MapPost("/{id}/fork", (HttpContext h, string id, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.ForkAsync(Owner(h), id, body, ct));
        conversations.MapPost("/{id}/turns", (HttpContext h, string id, JsonObject body, AgentConversationStore s, CancellationToken ct) => s.SendAsync(Owner(h), id, body, ct));
        conversations.MapPost("/{id}/turns/{turnId}/approvals/{actionId}",
            (HttpContext h, string id, string turnId, string actionId, JsonObject body, AgentConversationStore s, CancellationToken ct) =>
                body["approved"] is JsonValue choice && choice.TryGetValue<bool>(out var approved)
                    ? s.ApproveAsync(Owner(h), id, turnId, actionId, approved, ct) : throw new BadHttpRequestException("Missing approval decision."));
        conversations.MapPost("/{id}/turns/{turnId}/user-input/{activityId}",
            (HttpContext h, string id, string turnId, string activityId, JsonObject body, AgentConversationStore s, CancellationToken ct) =>
                s.AnswerUserInputAsync(Owner(h), id, turnId, activityId, body, ct));
        conversations.MapPost("/{id}/turns/{turnId}/{command}",
            (HttpContext h, string id, string turnId, string command, JsonObject? body, AgentConversationStore s, CancellationToken ct) =>
                s.ControlAsync(Owner(h), id, turnId, command, body ?? [], ct));
        conversations.MapGet("/{id}/artifacts/{artifactId}", async (HttpContext h, string id, string artifactId, AgentConversationStore s, CancellationToken ct) =>
        {
            return AgentSharingEndpoints.FileResult(h, await s.OpenAsync(Owner(h), id, artifactId, ct));
        });
        conversations.MapGet("/{id}/events", async (HttpContext h, string id, string? watchTurnId, AgentConversationStore s, IIdentityService identity, CancellationToken ct) =>
        {
            var owner = Owner(h);
            var version = UserPrincipalFactory.GetSessionVersion(h.User)!.Value;
            var page = await s.PageAsync(owner, id, null, ct, watchTurnId);
            h.Response.ContentType = "text/event-stream";
            h.Response.Headers.CacheControl = "no-store";
            h.Response.Headers["X-Accel-Buffering"] = "no";
            string? previous = null;
            var lastSent = DateTime.MinValue;
            while (!ct.IsCancellationRequested)
            {
                var json = JsonSerializer.Serialize(page, JsonFiles.Options);
                if (json != previous || DateTime.UtcNow - lastSent >= TimeSpan.FromSeconds(12))
                {
                    await h.Response.WriteAsync(json == previous ? ": keep-alive\n\n" : $"event: snapshot\ndata: {json}\n\n", ct);
                    await h.Response.Body.FlushAsync(ct);
                    previous = json;
                    lastSent = DateTime.UtcNow;
                }
                watchTurnId = page.Turns.LastOrDefault(t => t.State == "AwaitingUserInput")?.Id ??
                    page.Turns.FirstOrDefault(t => t.Id == watchTurnId && t.State is ("Queued" or "Running" or "AwaitingApproval"))?.Id;
                await Task.Delay(1000, ct);
                if (await identity.ValidateSessionAsync(owner, version, ct) is null)
                {
                    return;
                }
                page = await s.PageAsync(owner, id, null, ct, watchTurnId);
            }
        });
        var workers = app.MapGroup("/api/agent-worker").AllowAnonymous().WithMetadata(new WorkerApiEndpointMetadata());
        workers.MapPost("/poll", async (HttpContext h, AgentConversationStore s, CancellationToken ct) =>
            await s.PollAsync(await AgentWorkerIdentity.RequireAsync(h, ct), ExecutionVersion(h), ct) is { } claim ? Results.Ok(claim) : Results.NoContent());
        var jobs = workers.MapGroup("/jobs/{id}").AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Items["agentWorker"] = await AgentWorkerIdentity.RequireAsync(ctx.HttpContext, ctx.HttpContext.RequestAborted);
            return await next(ctx);
        });
        jobs.MapPost("/heartbeat", (HttpContext h, string id, AgentConversationStore s, CancellationToken ct) =>
            s.HeartbeatAsync(Worker(h), id, Attempt(h), Lease(h), ct));
        jobs.MapGet("/input", (HttpContext h, string id, AgentConversationStore s, CancellationToken ct) =>
        {
            h.Response.Headers.CacheControl = "private, no-store";
            return s.InputAsync(Worker(h), id, Attempt(h), Lease(h), ExecutionVersion(h), ct);
        });
        jobs.MapPost("/progress", (HttpContext h, string id, JsonObject body, AgentConversationStore s, CancellationToken ct) =>
            s.ProgressAsync(Worker(h), id, Attempt(h), Lease(h), body, ct));
        jobs.MapGet("/imports/{fileId}", async (HttpContext h, string id, string fileId, AgentConversationStore s, CancellationToken ct) =>
            AgentSharingEndpoints.FileResult(h, await s.OpenImportAsync(Worker(h), id, Attempt(h), Lease(h), fileId, ct)));
        jobs.MapPost("/title", async (HttpContext h, string id, JsonObject body, AgentConversationStore s, CancellationToken ct) =>
        {
            await s.FinishTitleAsync(Worker(h), id, Lease(h), body["title"]?.GetValue<string>(),
                body["promptTokens"]?.GetValue<int>(), body["completionTokens"]?.GetValue<int>(), ct);
            return Results.NoContent();
        });
        jobs.MapPost("/tools/{callId}", (HttpContext h, string id, string callId, JsonObject body, AgentConversationStore s, CancellationToken ct) =>
            s.ToolAsync(Worker(h), id, Attempt(h), Lease(h), callId, body, ct));
        jobs.MapPost("/artifacts", (HttpContext h, string id, string name, AgentConversationStore s, CancellationToken ct) =>
            s.UploadAsync(Worker(h), id, Attempt(h), Lease(h), name, h.Request.Body, ct));
    }

    private static string Owner(HttpContext h) => h.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static string Worker(HttpContext h) => (string)h.Items["agentWorker"]!;
    private static int Attempt(HttpContext h) => int.TryParse(h.Request.Headers["X-Worker-Attempt"], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    private static int ExecutionVersion(HttpContext h) => int.TryParse(h.Request.Headers[AgentExecutionProtocol.VERSION_HEADER], NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 0;
    private static string Lease(HttpContext h) => h.Request.Headers["X-Worker-Lease"].ToString();
}
