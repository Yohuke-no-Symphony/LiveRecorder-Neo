using Yohuke.LiveRecorder.Application.Auth;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>为具有录播播放权限的成员交付时间轴摘要。</summary>
public static class SessionTimelineEndpoints
{
    /// <summary>注册独立于管理员财务分析的热度与互动记录接口。</summary>
    public static IEndpointRouteBuilder MapSessionTimelineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/sessions/{id}/timeline", SessionArchiveEndpoints.ReadTimelineAsync)
            .RequireAuthorization(UserPermissionNames.VIEW_LIVE_ARCHIVES);
        return endpoints;
    }
}
