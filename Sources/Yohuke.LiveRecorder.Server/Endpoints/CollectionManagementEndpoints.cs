using System.Security.Claims;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Application.Bilibili;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>共享采集管理入口，仅提供目标、策略及候选账号与节点。</summary>
public static class CollectionManagementEndpoints
{
    /// <summary>映射采集管理独立读取和策略存储。</summary>
    public static IEndpointRouteBuilder MapCollectionManagement(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/collection").RequireAuthorization(UserPermissionNames.MANAGE_ARCHIVE_COLLECTION);
        api.AddEndpointFilter((invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return next(invocation);
        });
        api.MapGet("/targets", async (IMongoContext context, ISettingsStore store, CancellationToken ct) =>
        {
            var streamers = await context.Collection<Streamer>("streamers")
                .Find(Builders<Streamer>.Filter.Ne(target => target.IsMonitored, false) |
                      Builders<Streamer>.Filter.Eq(target => target.DataCollectionEnabled, true))
                .SortBy(target => target.Name).ToListAsync(ct);
            var defaultLiveData = (await store.GetAsync(ct)).RecordDanmu;
            return Results.Ok(streamers.Select(target => CollectionTargetResponse.From(target, defaultLiveData)));
        });
        api.MapPatch("/targets/{id}/capture", CollectionTargetCapture.UpdateAsync);
        api.MapGet("/settings", async (ISettingsStore store, CancellationToken ct) =>
            Results.Ok((await store.GetAsync(ct)).EffectiveDataCollection()));
        api.MapGet("/schedule-context", async (ISettingsStore store, CancellationToken ct) =>
        {
            var settings = await store.GetAsync(ct);
            return Results.Ok(new { settings.TimeZone, DefaultLiveDataEnabled = settings.RecordDanmu });
        });
        api.MapPost("/refresh", async (string? kind, PlatformCollectionService service, ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(await service.RefreshAllAsync(ct,
                TaskProvenance.User(user.FindFirstValue(ClaimTypes.NameIdentifier)!, user.Identity?.Name ?? ""), kind)));
        api.MapPut("/settings", async (PlatformCollectionSettings request, PlatformCollectionService service,
            ISettingsStore store, CancellationToken ct) =>
        {
            await service.ValidateSettingsAsync(request, (await store.GetAsync(ct)).EffectiveDataCollection(), ct);
            var saved = await store.UpdateAsync(current =>
            {
                current.DataCollection = request;
                current.AudienceMedals = request.ToLegacyMedals();
                return current;
            }, ct);
            return Results.Ok(saved.EffectiveDataCollection());
        });
        api.MapGet("/accounts", async (IBilibiliService service, CancellationToken ct) =>
            Results.Ok((await service.ListAccountsAsync(ct)).Select(account => new
            {
                account.Id, account.UserName, account.Status, account.IsEffectiveDefault
            })));
        api.MapGet("/workers", async (IMongoContext context, WorkerConnectionStatusTracker connections, CancellationToken ct) =>
        {
            var workers = await context.Collection<TranscodeWorker>("transcodeWorkers")
                .Find(worker => worker.Kind == "Analytics" && worker.Enabled).SortBy(worker => worker.Name).ToListAsync(ct);
            return Results.Ok(workers.Select(worker => new
            {
                worker.Id, worker.Name,
                IsOnline = connections.IsOnline(worker.Id),
                Capabilities = new
                {
                    worker.Capabilities.AudienceMedalExecutionVersion, worker.Capabilities.GuardRosterExecutionVersion,
                    worker.Capabilities.PlatformCollectionExecutionVersion, worker.Capabilities.PlatformCommentExecutionVersion,
                    worker.Capabilities.ParallelPlatformCollectionVersion
                }
            }));
        });
        return endpoints;
    }
}
