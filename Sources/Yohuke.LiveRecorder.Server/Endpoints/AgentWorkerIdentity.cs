using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class AgentWorkerIdentity
{
    internal static async Task<string> RequireAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var service = http.RequestServices.GetRequiredService<TranscodeWorkerService>();
        var id = http.Request.Headers["X-Worker-Id"].ToString();
        var secret = http.Request.Headers["X-Worker-Secret"].ToString();
        if (id.Length is < 1 or > 128 || !await service.AuthenticateAsync(id, secret, cancellationToken) ||
            (await service.RequireAsync(id, cancellationToken)).Kind != "Agent")
        {
            throw new InfrastructureException(MessageCode.REQUEST_UNAUTHORIZED, 401);
        }
        return id;
    }
}
