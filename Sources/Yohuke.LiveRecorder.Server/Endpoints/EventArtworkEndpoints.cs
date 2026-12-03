using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>向已登录成员交付归档消息头像与表情图片。</summary>
public static class EventArtworkEndpoints
{
    /// <summary>注册稳定 UID 头像地址与按场次事件定位的图片地址。</summary>
    public static IEndpointRouteBuilder MapEventArtworkEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api").RequireAuthorization();
        api.MapGet("/audience/{uid:long}/avatar", async (long uid, HttpContext http, EventArtworkService artwork, CancellationToken ct) =>
        {
            return Image(await artwork.GetAudienceAvatarAsync(uid, ct), http);
        });
        var viewing = api.MapGroup("").RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        foreach (var prefix in new[] { "/sessions", "/live-archives" })
        {
            viewing.MapGet(prefix + "/{id}/events/{sequence:long}/avatar", ArchivedAvatarAsync);
            viewing.MapGet(prefix + "/{id}/events/{sequence:long}/emoticons/{index:int}", ArchivedEmoticonAsync);
        }
        return endpoints;
    }

    private static async Task<IResult> ArchivedAvatarAsync(string id, long sequence, HttpContext http, SessionArchiveService archives,
        EventArtworkService artwork, CancellationToken ct)
    {
        var session = await archives.GetAsync(id, ct);
        return Image(await artwork.GetAvatarAsync(session, sequence, ct), http, "private, no-cache, must-revalidate");
    }

    private static async Task<IResult> ArchivedEmoticonAsync(string id, long sequence, int index, HttpContext http, SessionArchiveService archives,
        EventArtworkService artwork, CancellationToken ct)
    {
        var session = await archives.GetAsync(id, ct);
        return Image(await artwork.GetEmoticonAsync(session, sequence, index, ct), http, "private, no-cache, must-revalidate");
    }

    private static IResult Image(ArtworkCacheLease? image, HttpContext http, string cacheControl = "private, max-age=300")
    {
        if (image is null)
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = cacheControl;
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return new ArtworkFileResult(image, lastModified: true);
    }
}
