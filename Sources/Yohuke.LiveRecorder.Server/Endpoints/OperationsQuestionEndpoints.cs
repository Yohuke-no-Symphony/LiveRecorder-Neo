using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Auth;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class OperationsQuestionEndpoints
{
    internal static void MapQuestions(this RouteGroupBuilder ai)
    {
        var turns = ai.MapGroup("/turns");
        turns.MapGet("", async (string id, string? before, bool? snapshot, HttpContext http, OperationsQuestionService questions, CancellationToken ct) =>
            Results.Ok(await questions.ListAsync(id, UserId(http), before, snapshot ?? false, ct)));
        turns.MapPost("", async (string id, OperationsQuestionRequest request, HttpContext http, OperationsQuestionService questions, CancellationToken ct) =>
        {
            var turn = await questions.CreateAsync(id, UserId(http), http.User.Identity?.Name ?? "", CultureInfo.CurrentUICulture.Name,
                request.ClientTurnId, request.Question, ct);
            return Results.Accepted($"/api/operations-analytics/reports/{id}/ai/turns/{turn.Id}", turn);
        }).RequireAuthorization(UserPermissionNames.GENERATE_ANALYTICS);
        turns.MapGet("/{turnId}", async (string id, string turnId, bool? snapshot, HttpContext http, OperationsQuestionService questions, CancellationToken ct) =>
            Results.Ok(await questions.ReadAsync(id, UserId(http), turnId, snapshot ?? false, ct)));
        turns.MapPost("/{turnId}/reply", async (string id, string turnId, OperationsQuestionReplyRequest request,
            HttpContext http, OperationsQuestionService questions, CancellationToken ct) =>
        {
            var turn = await questions.ReplyAsync(id, UserId(http), turnId, request.ClientReplyId, request.ClarificationId, request.Reply, ct);
            return Results.Accepted($"/api/operations-analytics/reports/{id}/ai/turns/{turnId}", turn);
        }).RequireAuthorization(UserPermissionNames.GENERATE_ANALYTICS);
        turns.MapPost("/{turnId}/cancel", async (string id, string turnId, HttpContext http, OperationsQuestionService questions, CancellationToken ct) =>
        {
            await questions.CancelAsync(id, UserId(http), turnId, ct);
            return Results.NoContent();
        }).RequireAuthorization(UserPermissionNames.GENERATE_ANALYTICS);
        turns.MapGet("/{turnId}/events", StreamAsync);
    }

    private static async Task<IResult> StreamAsync(string id, string turnId, bool? snapshot, HttpContext http,
        OperationsQuestionService questions, IIdentityService identity, CancellationToken cancellationToken)
    {
        if (UserPrincipalFactory.GetSessionVersion(http.User) is not { } sessionVersion)
        {
            return Results.Unauthorized();
        }
        var ownerId = UserId(http);
        var first = await questions.ReadAsync(id, ownerId, turnId, snapshot ?? false, cancellationToken);
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.Headers["X-Accel-Buffering"] = "no";
        return Results.Stream(async stream =>
        {
            var aborted = http.RequestAborted;
            await using var writer = new StreamWriter(stream, leaveOpen: true);
            var current = first;
            var lastAccess = DateTime.UtcNow;
            var lastDetails = JsonSerializer.Serialize(current with { Draft = "", Revision = 0 }, JsonFiles.Options);
            await SendAsync("turn", current.Revision, current);
            while (current.State is "Queued" or "Running")
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), aborted);
                var next = await questions.ReadLiveAsync(id, ownerId, turnId, current.Revision, current.RoomAliases, aborted);
                if (next is null && DateTime.UtcNow - lastAccess < TimeSpan.FromSeconds(10))
                {
                    continue;
                }
                var account = await identity.ValidateSessionAsync(ownerId, sessionVersion, aborted);
                if (account is null || account.Role != "Admin" && (!account.Permissions.Contains(PermissionIds.VIEW_RECORDINGS) ||
                    !account.Permissions.Contains(PermissionIds.VIEW_OPERATIONS_ANALYTICS)))
                {
                    return;
                }
                lastAccess = DateTime.UtcNow;
                if (next is null && current.State == "Queued")
                {
                    var refreshed = await questions.ReadAsync(id, ownerId, turnId, allowStaleSnapshot: true, aborted);
                    next = refreshed.Revision == current.Revision ? null : refreshed;
                }
                if (next is null)
                {
                    await writer.WriteAsync(": keep-alive\n\n".AsMemory(), aborted);
                    await writer.FlushAsync(aborted);
                    continue;
                }
                var details = JsonSerializer.Serialize(next with { Draft = "", Revision = 0 }, JsonFiles.Options);
                if (details != lastDetails)
                {
                    await SendAsync("turn", next.Revision, next);
                    lastDetails = details;
                }
                else if (next.Draft != current.Draft)
                {
                    await SendAsync("draft", next.Revision, new { next.Draft });
                }
                current = next;
            }

            async Task SendAsync<T>(string name, long revision, T payload)
            {
                var json = JsonSerializer.Serialize(payload, JsonFiles.Options);
                var frame = $"id: {revision.ToString(CultureInfo.InvariantCulture)}\nevent: {name}\ndata: {json}\n\n";
                await writer.WriteAsync(frame.AsMemory(), aborted);
                await writer.FlushAsync(aborted);
            }
        }, contentType: "text/event-stream");
    }

    private static string UserId(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
