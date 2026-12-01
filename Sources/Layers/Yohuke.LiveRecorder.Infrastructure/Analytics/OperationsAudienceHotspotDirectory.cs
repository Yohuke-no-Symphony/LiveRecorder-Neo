using System.Security.Cryptography;
using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAudienceHotspotDirectory(OperationsAnalyticsArchiveCatalog archives,
    OperationsAnalyticsIndexStore indexes, IMongoContext context, ISettingsStore settings, IAppPaths paths)
{
    private const int CACHE_VERSION = 2;
    private const long MINUTE_MS = 60_000;

    internal async Task<OperationsAudienceHotspotSnapshot> ReadAsync(string parentJobId, OperationsAnalyticsReportInput input,
        IReadOnlyList<AiAudienceArchiveSource> sources, string? uid, CancellationToken cancellationToken)
    {
        var inventory = await FindIndicesAsync(input, sources, cancellationToken);
        var scope = OperationsAudienceInspectionCache.Key(new
        {
            Version = CACHE_VERSION,
            input.Fingerprint,
            Uid = uid,
            Sources = sources,
            Indices = input.Sources
        });
        var cacheKey = OperationsAudienceInspectionCache.Key(new
        {
            Scope = scope,
            Inventory = inventory.Select(index => new { index.FixedSource.Id, index.RoomId, index.LastWriteUtcTicks })
        });
        return await OperationsAudienceInspectionCache.ReadOrBuildAsync(paths, context, parentJobId, "hotspots",
            (OperationsAudienceHotspotSnapshot saved) => saved.CacheKey == cacheKey && !string.IsNullOrEmpty(saved.Revision) &&
                saved.AvailableSourceIds is not null &&
                saved.Hotspots is not null && saved.Baselines is not null,
            token => BuildAsync(cacheKey, scope, inventory, input.TimeZone, uid, token), cancellationToken);
    }

    private async Task<List<OperationsAudienceHotspotSourceIndex>> FindIndicesAsync(OperationsAnalyticsReportInput input,
        IReadOnlyList<AiAudienceArchiveSource> sources, CancellationToken cancellationToken)
    {
        var allowed = sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
        var frozen = input.Sources.Where(source => allowed.ContainsKey(source.Id)).OrderBy(source => source.Id, StringComparer.Ordinal).ToArray();
        var range = OperationsAnalyticsCalendar.RangeUtc(input);
        var current = (await archives.FindScopeAsync(input.Query, await settings.GetAsync(cancellationToken), cancellationToken, range))
            .ToDictionary(archive => archive.Input.SessionId, StringComparer.Ordinal);
        var result = new List<OperationsAudienceHotspotSourceIndex>();
        var jobs = context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION);
        foreach (var batch in frozen.Chunk(128))
        {
            var ids = batch.Select(item => item.SessionId).ToArray();
            var ready = (await jobs.Find(job => ids.Contains(job.Id) && job.Kind == OperationsAnalyticsAssignment.INDEX_SESSION &&
                    job.State == "Completed").ToListAsync(cancellationToken)).ToDictionary(job => job.Id, StringComparer.Ordinal);
            foreach (var item in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = allowed[item.Id];
                if (!current.TryGetValue(item.SessionId, out var archive) ||
                    OperationsAudienceArchiveReader.DescribeSource(input, item, archive, source.Room, range) != source ||
                    !ready.TryGetValue(item.SessionId, out var job) || job.Fingerprint != item.Fingerprint ||
                    job.IndexSha256 != item.Sha256 || job.IndexLength != item.Length || item.Length <= 0)
                {
                    continue;
                }
                var file = new FileInfo(indexes.IndexPath(job));
                if (file.Exists && file.Length == item.Length)
                {
                    result.Add(new(source, item, archive.Input.RoomId, file.FullName, file.LastWriteTimeUtc.Ticks));
                }
            }
        }
        return result;
    }

    private static async Task<OperationsAudienceHotspotSnapshot> BuildAsync(string cacheKey, string scope,
        IReadOnlyList<OperationsAudienceHotspotSourceIndex> inventory, string timeZone, string? uid, CancellationToken cancellationToken)
    {
        var available = new List<string>();
        var hotspots = new List<AiHotspotWindow>();
        var baselines = new List<AiHotspotWindow>();
        foreach (var item in inventory)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var buckets = await ReadBucketsAsync(item, timeZone, uid, cancellationToken);
            if (buckets is null)
            {
                continue;
            }
            available.Add(item.Source.Id);
            hotspots.AddRange(AiHotspotSelection.Find(item.Source.Id, buckets, item.Source.FromMs, item.Source.ToMs, false, cancellationToken));
            baselines.AddRange(AiHotspotSelection.Find(item.Source.Id, buckets, item.Source.FromMs, item.Source.ToMs, true, cancellationToken));
        }
        var revision = OperationsAudienceInspectionCache.Key(new { Scope = scope, AvailableSources = available });
        return new(cacheKey, revision, [.. available],
            hotspots.OrderByDescending(window => window.DanmuUsers).ThenByDescending(window => window.DanmuCount)
                .ThenBy(window => window.SourceId, StringComparer.Ordinal).ThenBy(window => window.PeakMs).ToArray(),
            baselines.OrderBy(window => window.SourceId, StringComparer.Ordinal).ThenBy(window => window.PeakMs).ToArray());
    }

    private static async Task<AiMetricBucket[]?> ReadBucketsAsync(OperationsAudienceHotspotSourceIndex item,
        string timeZone, string? uid, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length != item.FixedSource.Length ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken)) != item.FixedSource.Sha256)
            {
                return null;
            }
            stream.Position = 0;
            var index = await JsonSerializer.DeserializeAsync<OperationsAnalyticsIndex>(stream, WorkerProtocol.JsonOptions, cancellationToken);
            return index is { SchemaVersion: OperationsAnalyticsIndex.CURRENT_SCHEMA_VERSION, Rows: not null } &&
                index.SessionId == item.FixedSource.SessionId && index.Fingerprint == item.FixedSource.Fingerprint &&
                index.StartedAtUtc == item.Source.StartedAtUtc && index.RoomId == item.RoomId && index.TimeZone == timeZone
                ? Project(index, item.Source, uid, cancellationToken)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    private static AiMetricBucket[] Project(OperationsAnalyticsIndex index, AiAudienceArchiveSource source,
        string? uid, CancellationToken cancellationToken)
    {
        var buckets = new Dictionary<long, AiMetricBucket>();
        var knownSpeakers = new HashSet<(long Minute, string Uid)>();
        foreach (var row in index.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row is null || row.DanmuCount != (row.DanmuFacts?.Count ?? 0))
            {
                throw new InvalidDataException("A fixed index chat count does not match its timestamp facts.");
            }
            if (row.DanmuFacts is not { Count: > 0 } facts || uid is not null && row.UserId != uid)
            {
                continue;
            }
            if (row.MinuteStartUtc is not { } minute)
            {
                throw new InvalidDataException("A fixed index row is missing its minute.");
            }
            var relativeTicks = minute.Ticks - source.StartedAtUtc.Ticks;
            foreach (var fact in facts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (fact.OffsetTicks < 0 || fact.OffsetTicks >= TimeSpan.TicksPerMinute)
                {
                    throw new InvalidDataException("A fixed index chat offset exceeds one minute.");
                }
                var ticks = relativeTicks + fact.OffsetTicks;
                var offsetMs = ticks / (double)TimeSpan.TicksPerMillisecond;
                if (offsetMs < source.FromMs || offsetMs >= source.ToMs)
                {
                    continue;
                }
                var minuteMs = ticks / TimeSpan.TicksPerMinute * MINUTE_MS;
                if (!buckets.TryGetValue(minuteMs, out var bucket))
                {
                    var start = Math.Max(minuteMs, source.FromMs);
                    bucket = new() { OffsetMs = start, DurationMs = Math.Min(minuteMs + MINUTE_MS, source.ToMs) - start, DanmuUsers = 0 };
                    buckets.Add(minuteMs, bucket);
                }
                bucket.DanmuCount = checked(bucket.DanmuCount + 1);
                if (row.UserId is { } speaker && knownSpeakers.Add((minuteMs, speaker)))
                {
                    bucket.DanmuUsers++;
                }
            }
        }
        return buckets.Values.OrderBy(bucket => bucket.OffsetMs).ToArray();
    }
}
