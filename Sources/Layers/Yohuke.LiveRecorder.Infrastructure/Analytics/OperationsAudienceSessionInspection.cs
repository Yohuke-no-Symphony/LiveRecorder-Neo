using System.Text.Json;
using System.Text.RegularExpressions;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAudienceSessionInspection(OperationsAudienceArchiveReader archiveReader,
    OperationsAnalyticsArchiveCatalog archives, OperationsAnalyticsIndexStore indexes, EventArchiveReader reader,
    IMongoContext context, ISettingsStore settings, IAppPaths paths)
{
    private const int METRIC_CACHE_VERSION = 1;
    private readonly OperationsAudienceHotspotDirectory hotspots = new(archives, indexes, context, settings, paths);

    internal async Task<bool> IsCurrentHotspotRevisionAsync(string parentJobId, OperationsAnalyticsReportInput input,
        IReadOnlyList<AiAudienceArchiveSource> sources, string? uid, string revision, CancellationToken cancellationToken) =>
        (await hotspots.ReadAsync(parentJobId, input, sources, uid, cancellationToken)).Revision == revision;

    internal async Task<AiSessionInspectionPage> ReadAsync(string parentJobId, OperationsAnalyticsReportInput input,
        IReadOnlyList<AiAudienceArchiveSource> sources, string? uid, AiSessionInspectionQuery query, bool canViewAnalytics,
        CancellationToken cancellationToken)
    {
        var limit = query.Limit ?? AiSessionInspectionQuery.DEFAULT_PAGE_SIZE;
        var cursor = query.Cursor ?? 0;
        var source = query.SourceId is null ? null : sources.FirstOrDefault(item => item.Id == query.SourceId);
        if (cursor < 0 || limit is < 1 or > AiSessionInspectionQuery.MAXIMUM_PAGE_SIZE || query.SourceId is not null && source is null)
        {
            return Error(MessageCode.REQUEST_INVALID);
        }
        try
        {
            return query.Kind switch
            {
                AiSessionInspectionQuery.HOTSPOTS when query.FromMs is null && query.ToMs is null =>
                    await ReadHotspotsAsync(parentJobId, input, sources, uid, query, cursor, limit, cancellationToken),
                AiSessionInspectionQuery.METRICS when source is not null && !query.Baseline =>
                    await ReadMetricsAsync(parentJobId, input, source, query, canViewAnalytics, cursor, limit, cancellationToken),
                _ => Error(MessageCode.REQUEST_INVALID)
            };
        }
        catch (RegexMatchTimeoutException)
        {
            return Error(MessageCode.TRANSLATION_DANMU_PATTERN_TIMEOUT);
        }
        catch (InfrastructureException error) when (error.Code == nameof(MessageCode.TRANSLATION_DANMU_PATTERN_INVALID))
        {
            return Error(MessageCode.TRANSLATION_DANMU_PATTERN_INVALID);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            InfrastructureException { StatusCode: 404 or 409 or 410 })
        {
            return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
        }
    }

    private async Task<AiSessionInspectionPage> ReadHotspotsAsync(string parentJobId, OperationsAnalyticsReportInput input,
        IReadOnlyList<AiAudienceArchiveSource> sources, string? uid, AiSessionInspectionQuery query, int cursor, int limit,
        CancellationToken cancellationToken)
    {
        var catalog = await hotspots.ReadAsync(parentJobId, input, sources, uid, cancellationToken);
        var windows = query.Baseline ? catalog.Baselines : catalog.Hotspots;
        var available = catalog.AvailableSourceIds.Length;
        var sourceCount = sources.Count;
        if (query.SourceId is { } id)
        {
            if (!catalog.AvailableSourceIds.Contains(id, StringComparer.Ordinal))
            {
                return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
            }
            windows = windows.Where(window => window.SourceId == id).ToArray();
            available = sourceCount = 1;
        }
        return cursor > windows.Length ? Error(MessageCode.REQUEST_INVALID) : new()
        {
            SourceId = query.SourceId,
            SourceCount = sourceCount,
            AvailableSourceCount = available,
            Windows = windows.Skip(cursor).Take(limit).ToArray(),
            NextCursor = NextCursor(cursor, limit, windows.Length),
            Revision = catalog.Revision
        };
    }

    private async Task<AiSessionInspectionPage> ReadMetricsAsync(string parentJobId, OperationsAnalyticsReportInput input,
        AiAudienceArchiveSource source, AiSessionInspectionQuery query, bool canViewAnalytics, int cursor, int limit,
        CancellationToken cancellationToken)
    {
        var from = query.FromMs ?? source.FromMs;
        var to = query.ToMs ?? source.ToMs;
        if (query.FromMs.HasValue != query.ToMs.HasValue || !double.IsFinite(from) || !double.IsFinite(to) ||
            from < source.FromMs || to > source.ToMs || to <= from)
        {
            return Error(MessageCode.REQUEST_INVALID);
        }
        if (!canViewAnalytics)
        {
            return new() { Error = AiSessionInspectionPage.METRICS_FORBIDDEN };
        }

        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var archive = await archiveReader.FindAsync(input, source, range, cancellationToken);
        if (archive is null)
        {
            return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
        }
        var revision = OperationsAudienceInspectionCache.Key(new
        {
            Version = METRIC_CACHE_VERSION, ReportFingerprint = input.Fingerprint, SourceId = source.Id,
            ArchiveFingerprint = archive.Input.Fingerprint, FromMs = from, ToMs = to
        });
        var buckets = await OperationsAudienceInspectionCache.ReadOrBuildAsync(paths, context, parentJobId, "metrics-" + revision,
            (List<AiMetricBucket> _) => true, token => ProjectMetricsAsync(archive, from, to, token), cancellationToken);
        if (await archiveReader.FindAsync(input, source, range, cancellationToken) is null)
        {
            return Error(MessageCode.AI_SOURCE_UNAVAILABLE);
        }
        return cursor > buckets.Count ? Error(MessageCode.REQUEST_INVALID) : new()
        {
            SourceId = source.Id,
            FromMs = from,
            ToMs = to,
            SourceCount = 1,
            AvailableSourceCount = 1,
            Buckets = buckets.Skip(cursor).Take(limit).ToArray(),
            NextCursor = NextCursor(cursor, limit, buckets.Count),
            Revision = revision
        };
    }

    private async Task<List<AiMetricBucket>> ProjectMetricsAsync(OperationsAnalyticsArchive archive, double from, double to,
        CancellationToken cancellationToken)
    {
        var sources = archive.Input.Sources.Where(source => source.IsAvailable).Select(source => new AnalyticsProjectionSource
        {
            OffsetMs = source.OffsetMs,
            FromMs = source.FromMs,
            ToMs = source.ToMs,
            EvidenceSourceId = source.Id,
            ReadAsync = token => reader.EnumerateAsync(archive.SourcePaths[source.Id], source.Length, token)
        }).ToArray();
        var projection = await new AnalyticsProjectionEngine().BuildAsync(sources, new()
        {
            FixedEndMs = archive.Input.DurationMs,
            FromMs = from,
            ToMs = to,
            TranslationPattern = TranslationDanmuPattern.Create(archive.Input.TranslationPattern)
        }, cancellationToken);
        return AiMetricProjection.Project(projection.Report);
    }

    private static int? NextCursor(int cursor, int limit, int count) => count - cursor > limit ? cursor + limit : null;

    private static AiSessionInspectionPage Error(MessageCode code) => new() { Error = code.ToString() };
}
