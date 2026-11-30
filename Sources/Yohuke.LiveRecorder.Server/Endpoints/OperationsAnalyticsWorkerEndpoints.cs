using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Server.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>仅向当前持租约的分析节点交付归档并接收索引成品。</summary>
public static class OperationsAnalyticsWorkerEndpoints
{
    /// <summary>注册归档下载、分段上传和成品提交接口。</summary>
    public static IEndpointRouteBuilder MapOperationsAnalyticsWorkerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var worker = endpoints.MapGroup("/api/worker/analytics/jobs/{jobId}").AllowAnonymous()
            .WithMetadata(new WorkerApiEndpointMetadata()).AddEndpointFilter<WorkerApiAuthenticationFilter>();

        worker.MapGet("/input", async (string jobId, HttpContext http, OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await service.GetInputAsync(Lease(jobId, http), ct));
        });
        worker.MapGet("/sources/{sourceId}", async (string jobId, string sourceId, HttpContext http,
            OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            var stream = await service.OpenSourceAsync(Lease(jobId, http), sourceId, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(stream, "application/x-ndjson", enableRangeProcessing: true);
        });
        worker.MapGet("/report-input", async (string jobId, HttpContext http, OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await service.GetReportInputAsync(Lease(jobId, http), ct));
        });
        worker.MapGet("/report-sources/{sourceId}", async (string jobId, string sourceId, HttpContext http,
            OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            var stream = await service.OpenReportSourceAsync(Lease(jobId, http), sourceId, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(stream, "application/json", enableRangeProcessing: true);
        });
        worker.MapMethods("/index", [HttpMethods.Head], async (string jobId, HttpContext http,
            OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            var offset = await service.GetUploadOffsetAsync(Lease(jobId, http), NumberHeader(http, "Upload-Length"), ct);
            return Offset(http, offset);
        });
        worker.MapPut("/index", async (string jobId, HttpContext http, OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            if (http.Request.ContentLength is not { } chunkLength || chunkLength is <= 0 or > 8 * 1024 * 1024)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            var offset = await service.UploadAsync(Lease(jobId, http), NumberHeader(http, "Upload-Offset"),
                NumberHeader(http, "Upload-Length"), chunkLength, http.Request.Body, ct);
            return Offset(http, offset);
        });
        worker.MapPost("/complete", async (string jobId, OperationsAnalyticsIndexUpload upload, HttpContext http,
            OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            await service.CompleteAsync(Lease(jobId, http), upload, ct);
            return Results.NoContent();
        });
        worker.MapPost("/finish", async (string jobId, WorkerJobResult result, HttpContext http,
            OperationsAnalyticsExecutionService service, CancellationToken ct) =>
        {
            await service.FinishAsync(Lease(jobId, http), result, ct);
            return Results.NoContent();
        });
        return endpoints;
    }

    private static OperationsAnalyticsLease Lease(string jobId, HttpContext http)
    {
        var token = http.Request.Headers["X-Analytics-Lease-Token"].ToString();
        if (jobId.Length is < 1 or > 128 || token.Length is < 1 or > 256 ||
            !int.TryParse(http.Request.Headers["X-Analytics-Attempt"], NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) ||
            attempt <= 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return new(jobId, http.Request.Headers["X-Worker-Id"].ToString(), attempt, token);
    }

    private static long NumberHeader(HttpContext http, string name) =>
        long.TryParse(http.Request.Headers[name], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : throw new InfrastructureException(MessageCode.REQUEST_INVALID);

    private static IResult Offset(HttpContext http, long offset)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers["Upload-Offset"] = offset.ToString(CultureInfo.InvariantCulture);
        return Results.NoContent();
    }
}
