using System.Security.Cryptography;
using System.Text.Json;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

internal sealed class AiAudienceToolExecution(AiAudienceToolReceiptStore receipts, OperationsAudiencePreferencesService audience)
{
    internal async Task<AiAudienceArchivePage> ReadArchiveAsync(AiAnalysisJob job, AiAudienceArchiveSource source,
        AiAudienceArchiveQuery query, Func<Task> requireLease, Func<AiAudienceToolReceipt, Task<AiAudienceToolReceipt>> publish,
        CancellationToken cancellationToken)
    {
        if (job.AudienceUid is not null && query.Kind == "LiveMarker")
        {
            return new() { Error = "REQUEST_INVALID" };
        }
        var id = AiAudienceToolReceiptStore.PageId(job.Id, Hash(query));
        if (await receipts.ReadAsync(id, cancellationToken) is { Archive: { } saved })
        {
            return await ReplayAsync(saved);
        }
        var window = Hash(query with { Cursor = null, Limit = 0 });
        var preceding = query.Cursor is { } cursor
            ? await receipts.ReadRevisionAsync(job.Id, window, cursor, cancellationToken) : null;
        if (query.Cursor.HasValue && preceding is null)
        {
            return new() { Error = "REQUEST_INVALID" };
        }

        AiAudienceArchivePage page;
        try
        {
            page = await audience.ReadArchiveAsync(job, source, query, cancellationToken);
        }
        catch (Exception error) when (SourceUnavailable(error))
        {
            return new() { Error = "AI_SOURCE_UNAVAILABLE" };
        }
        if (page.Error is not null)
        {
            return page;
        }
        if (page.Items.Count > query.Limit || !ValidNext(query.Cursor, page.NextCursor) ||
            string.IsNullOrEmpty(page.Revision) || preceding is not null && preceding != page.Revision)
        {
            return new() { Error = "AI_SOURCE_UNAVAILABLE" };
        }

        var receipt = await publish(new()
        {
            Id = id, JobId = job.Id, WindowKey = window, Revision = page.Revision, NextCursor = page.NextCursor,
            EvidenceIds = page.Items.Select(item => item.Id).ToArray(), Archive = page
        });
        return await ReplayAsync(receipt.Archive!);

        async Task<AiAudienceArchivePage> ReplayAsync(AiAudienceArchivePage recorded)
        {
            try
            {
                if (!await audience.IsArchiveRevisionCurrentAsync(job, source, query.Kind, recorded.Revision!, cancellationToken))
                {
                    return new() { Error = "AI_SOURCE_UNAVAILABLE" };
                }
            }
            catch (Exception error) when (SourceUnavailable(error))
            {
                return new() { Error = "AI_SOURCE_UNAVAILABLE" };
            }
            await requireLease();
            return recorded;
        }
    }

    internal async Task<AiSessionInspectionPage> InspectAsync(AiAnalysisJob job, AiSessionInspectionQuery query,
        Func<Task> requireLease, Func<AiAudienceToolReceipt, Task<AiAudienceToolReceipt>> publish, CancellationToken cancellationToken)
    {
        var metrics = query.Kind == AiSessionInspectionQuery.METRICS;
        if (metrics && !await audience.CanViewSessionAnalyticsAsync(job.OwnerId, cancellationToken))
        {
            return new() { Error = AiSessionInspectionPage.METRICS_FORBIDDEN };
        }
        var id = AiAudienceToolReceiptStore.PageId(job.Id, Hash(query));
        if (await receipts.ReadAsync(id, cancellationToken) is { Inspection: { } saved })
        {
            if (!metrics)
            {
                try
                {
                    if (!await audience.IsHotspotRevisionCurrentAsync(job, saved.Revision!, cancellationToken))
                    {
                        return new() { Error = "AI_SOURCE_UNAVAILABLE" };
                    }
                }
                catch (Exception error) when (SourceUnavailable(error))
                {
                    return new() { Error = "AI_SOURCE_UNAVAILABLE" };
                }
            }
            return await ReplyAsync(saved);
        }
        var window = Hash(query with { Cursor = null, Limit = null });
        var preceding = query.Cursor is { } cursor
            ? await receipts.ReadRevisionAsync(job.Id, window, cursor, cancellationToken) : null;
        if (query.Cursor.HasValue && preceding is null)
        {
            return new() { Error = "REQUEST_INVALID" };
        }

        AiSessionInspectionPage page;
        try
        {
            page = await audience.InspectSessionAsync(job, query, cancellationToken);
        }
        catch (Exception error) when (SourceUnavailable(error))
        {
            return new() { Error = "AI_SOURCE_UNAVAILABLE" };
        }
        if (page.Error is not null)
        {
            return page;
        }
        if (string.IsNullOrEmpty(page.Revision) || !ValidNext(query.Cursor, page.NextCursor) ||
            preceding is not null && preceding != page.Revision ||
            page.Windows.Count + page.Buckets.Count > (query.Limit ?? AiSessionInspectionQuery.DEFAULT_PAGE_SIZE))
        {
            return new() { Error = "AI_SOURCE_UNAVAILABLE" };
        }

        if (page.Windows.Count > 0 || page.Buckets.Count > 0)
        {
            page = page with
            {
                Evidence = new()
                {
                    Id = "m" + Hash(new { id, page.Revision })[..24], Kind = "Metrics",
                    Label = InspectionLabel(job.AudienceInput!.Language, metrics),
                    Text = JsonSerializer.Serialize(page, JsonFiles.Options),
                    SourceId = page.SourceId, OffsetMs = page.FromMs
                }
            };
        }
        var receipt = await publish(new()
        {
            Id = id, JobId = job.Id, WindowKey = window, Revision = page.Revision, NextCursor = page.NextCursor,
            EvidenceIds = page.Evidence is { } evidence ? [evidence.Id] : [],
            RequiresSessionAnalytics = metrics, Inspection = page
        });
        return receipt.Revision == page.Revision ? await ReplyAsync(receipt.Inspection!) : new() { Error = "AI_SOURCE_UNAVAILABLE" };

        async Task<AiSessionInspectionPage> ReplyAsync(AiSessionInspectionPage recorded)
        {
            await requireLease();
            return metrics && !await audience.CanViewSessionAnalyticsAsync(job.OwnerId, cancellationToken)
                ? new() { Error = AiSessionInspectionPage.METRICS_FORBIDDEN } : recorded;
        }
    }

    private static bool ValidNext(int? current, int? next) => next is null || next > (current ?? 0);

    private static bool SourceUnavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InfrastructureException { StatusCode: 404 or 409 or 410 };

    private static string Hash<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, JsonFiles.Options)));

    private static string InspectionLabel(string language, bool metrics) => language switch
    {
        "en-US" => metrics ? "Recording statistics" : "Discussion windows",
        "ja-JP" => metrics ? "配信の統計" : "コメントが集まった時間帯",
        _ => metrics ? "场次统计" : "讨论时段"
    };
}
