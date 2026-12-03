using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentArchiveStore(IMongoContext context, IAppPaths paths, ISettingsStore settings,
    SessionArchiveService archives, LibraryService library, EventArchiveReader events)
{
    private IMongoCollection<AgentSourceSnapshot> Snapshots => context.Collection<AgentSourceSnapshot>("agent_source_snapshots");

    internal static async Task<Dictionary<string, (SessionArchiveState State, bool PurgedFromTrash)>> VisibleSourceStatesAsync(IMongoContext context,
        IEnumerable<string> sources, CancellationToken ct)
    {
        var states = new Dictionary<string, (SessionArchiveState State, bool PurgedFromTrash)>(StringComparer.Ordinal);
        var sessions = context.Collection<BroadcastSession>("sessions");
        foreach (var ids in sources.Distinct(StringComparer.Ordinal).Chunk(128))
        {
            var rows = await sessions.Find(s => ids.Contains(s.Id) && !s.IsHidden && !s.IsTrashed && s.ProjectionReady)
                .Project(s => new { s.Id, s.ArchiveState, s.ArchivePurgedFromTrashAtUtc }).ToListAsync(ct);
            foreach (var row in rows)
            {
                states.Add(row.Id, (row.ArchiveState, row.ArchivePurgedFromTrashAtUtc.HasValue));
            }
        }
        return states;
    }

    internal static async Task<bool> AreSourcesVisibleAsync(IMongoContext context, IEnumerable<string> sources, CancellationToken ct)
    {
        var ids = sources.Distinct(StringComparer.Ordinal).ToArray();
        return (await VisibleSourceStatesAsync(context, ids, ct)).Count == ids.Length;
    }

    internal Task<SessionDetail> VisibleAsync(string sessionId, CancellationToken ct) => archives.GetAnalysisAsync(sessionId, ct);

    internal async Task<SessionDetail> MediaAsync(string sessionId, CancellationToken ct)
    {
        var detail = await library.GetAsync(sessionId, ct);
        if (detail.Session.IsHidden)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
        return detail;
    }

    internal async Task<AgentSourceSnapshot> PinAsync(string ownerId, string sessionId, DateTime asOfUtc, CancellationToken ct, string? turnId)
    {
        asOfUtc = new DateTime(asOfUtc.Ticks - asOfUtc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        var detail = await VisibleAsync(sessionId, ct);
        var session = detail.Session;
        if (session.CreatedAtUtc > asOfUtc || session.StartedAtUtc >= asOfUtc)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
        var id = Key($"{ownerId}:{asOfUtc.Ticks}:{sessionId}");
        var snapshot = await Snapshots.Find(item => item.Id == id).FirstOrDefaultAsync(ct);
        if (snapshot is null)
        {
            var sources = new List<AgentPinnedSource>();
            foreach (var source in SessionGroupingService.Sources(session, detail.DurationMs))
            {
                var directory = Path.Combine(MediaPaths.Resolve(paths.RecordsDirectory, source.DirectoryPath), "弹幕");
                await using var file = await events.OpenSnapshotAsync(directory, ct);
                var length = file?.CommittedLength ?? 0;
                var hash = file is null ? "" : (await SessionEventSnapshotService.HashAsync(file, length, null, ct)).Hash;
                sources.Add(new(source.DirectoryPath, source.StartOffsetMs, source.FromMs, source.ToMs, length, hash));
            }
            var duration = (asOfUtc - session.StartedAtUtc).TotalMilliseconds;
            snapshot = new()
            {
                Id = id, OwnerId = ownerId, SessionId = sessionId, AsOfUtc = asOfUtc, Revision = session.MediaRevision,
                EndMs = session.EndedAtUtc.HasValue ? Math.Min(duration, detail.DurationMs) : duration,
                Pattern = TranslationDanmuPattern.Resolve(session, await settings.GetAsync(ct)), Sources = sources.ToArray(),
                Gaps = detail.Gaps.Where(gap => gap.StartMs < duration).ToArray()
            };
            await using var guard = turnId is null ? null : await MediaJobExecutionLock.AcquireAsync(paths, AgentConversationStore.CATALOG_LOCK, ct);
            if (turnId is not null)
            {
                var conversation = await context.Collection<AgentTurn>("agent_turns").Find(turn => turn.Id == turnId &&
                    turn.OwnerId == ownerId && turn.CreatedAtUtc == asOfUtc && turn.Kind == "chat").Project(turn => turn.ConversationId).FirstOrDefaultAsync(ct);
                if (conversation is null || !await context.Collection<AgentConversation>("agent_conversations")
                        .Find(chat => chat.Id == conversation && chat.OwnerId == ownerId && !chat.Deleted).AnyAsync(ct))
                {
                    throw new InfrastructureException(MessageCode.LIBRARY_FILE_NOT_FOUND, 404);
                }
            }
            try
            {
                await Snapshots.InsertOneAsync(snapshot, cancellationToken: ct);
            }
            catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                snapshot = await Snapshots.Find(item => item.Id == id).SingleAsync(ct);
            }
        }
        if (snapshot.Revision != session.MediaRevision)
        {
            throw new InfrastructureException(MessageCode.SESSION_CONFIGURATION_CHANGED, 409);
        }
        return snapshot;
    }

    internal async IAsyncEnumerable<RecordedEventEnvelope> ReadAsync(AgentPinnedSource source, DateTime asOfUtc,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (source.Length == 0)
        {
            yield break;
        }
        var directory = Path.Combine(MediaPaths.Resolve(paths.RecordsDirectory, source.Directory), "弹幕");
        await using var file = await events.OpenSnapshotAsync(directory, ct);
        if (file is null || file.CommittedLength < source.Length ||
            (await SessionEventSnapshotService.HashAsync(file, source.Length, null, ct)).Hash != source.Hash)
        {
            throw new InfrastructureException(MessageCode.SESSION_CONFIGURATION_CHANGED, 409);
        }
        await foreach (var item in EventArchiveReader.EnumerateAsync(file.Stream, source.Length, ct))
        {
            if (item.ReceivedAtUtc <= asOfUtc)
            {
                yield return item;
            }
        }
        if ((await SessionEventSnapshotService.HashAsync(file, source.Length, null, ct)).Hash != source.Hash)
        {
            throw new InfrastructureException(MessageCode.SESSION_CONFIGURATION_CHANGED, 409);
        }
    }

    internal Task<AnalyticsProjectionResult> MetricsAsync(AgentSourceSnapshot snapshot, double from, double to, CancellationToken ct)
    {
        var sources = snapshot.Sources.Select(source => new AnalyticsProjectionSource
        {
            OffsetMs = source.OffsetMs, FromMs = source.FromMs, ToMs = source.ToMs,
            ReadAsync = token => ReadAsync(source, snapshot.AsOfUtc, token)
        }).ToArray();
        return new AnalyticsProjectionEngine().BuildAsync(sources, new()
        {
            FixedEndMs = snapshot.EndMs, FromMs = from, ToMs = to, TranslationPattern = TranslationDanmuPattern.Create(snapshot.Pattern),
            CaptureContributions = true
        }, ct);
    }

    internal static string Key(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
