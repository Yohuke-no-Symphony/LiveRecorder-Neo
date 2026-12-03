using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Library.LiveMarkers;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Recording;

namespace Yohuke.LiveRecorder.Infrastructure.Storage;

/// <summary>独立彻底删除直播场次数据，保留当前录像和其他场次仍在使用的归档。</summary>
public sealed class SessionArchivePurgeService(IMongoContext context, IAppPaths paths, StorageUsageService? usage = null)
{
    private IMongoCollection<BroadcastSession> Sessions => context.Collection<BroadcastSession>("sessions");
    private string Root => MediaPaths.Resolve(paths.RecordsDirectory, Path.Combine(".work", "archive-purges"));

    /// <summary>持久化删除意图及不可恢复的墓碑，再清理场次数据。</summary>
    public async Task PurgeAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        await PurgeUnderLibraryLockAsync(id, cancellationToken);
    }

    internal async Task PurgeUnderLibraryLockAsync(string id, CancellationToken cancellationToken)
    {
        var session = await Sessions.Find(x => x.Id == id && !x.IsHidden && !x.IsTrashed && x.ProjectionReady)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        var path = MediaPaths.Resolve(Root, session.Id + ".json");
        if (File.Exists(path))
        {
            await CompleteAsync(path, await ReadAsync<SessionArchivePurgeJournal>(path, cancellationToken), cancellationToken);
            return;
        }
        if (session.ArchiveState == SessionArchiveState.Purged)
        {
            return;
        }
        if (session.EndedAtUtc is null || session.State is "Recording" or "Waiting" or "Finalizing")
        {
            throw new InfrastructureException(MessageCode.LIBRARY_DELETE_RECORDING_ACTIVE, 409);
        }
        await LiveMarkerProjectionGuard.EnsureWritableAsync(paths.RecordsDirectory, id, cancellationToken);

        var journal = new SessionArchivePurgeJournal
        {
            SessionId = session.Id,
            SessionDirectory = session.DirectoryPath,
            SourceDirectories = SessionArchiveMetadata.SourceDirectories(session).Distinct().ToArray()
        };
        await JsonFiles.WriteAsync(path, journal, cancellationToken);
        await CompleteAsync(path, journal, cancellationToken);
    }

    internal async Task MaintainAsync(CancellationToken cancellationToken)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        if (!Directory.Exists(Root))
        {
            return;
        }
        foreach (var path in Directory.EnumerateFiles(Root, "*.json"))
        {
            var journal = await ReadAsync<SessionArchivePurgeJournal>(path, cancellationToken);
            await CompleteAsync(path, journal, cancellationToken);
        }
    }

    private async Task CompleteAsync(string journalPath, SessionArchivePurgeJournal journal, CancellationToken ct)
    {
        await SetArchiveStateAsync(journal.SessionId, journal.SessionDirectory, SessionArchiveState.Purged, ct);
        foreach (var directory in await UnreferencedDirectoriesAsync(journal, ct))
        {
            DeleteSource(directory);
        }

        DeleteFile(Path.Combine(journal.SessionDirectory, "分析", "summary.json"));
        DeleteFile(Path.Combine(journal.SessionDirectory, "分析", "timeline.json"));
        File.Delete(journalPath);
        usage?.Invalidate();
    }

    internal async Task SetArchiveStateAsync(string id, string sessionDirectory, SessionArchiveState state, CancellationToken ct)
    {
        var path = MediaPaths.Resolve(paths.RecordsDirectory, Path.Combine(sessionDirectory, "场次.json"));
        var manifest = File.Exists(path) ? await ReadAsync<SessionManifest>(path, ct) : null;
        var session = await Sessions.Find(x => x.Id == id).FirstOrDefaultAsync(ct) ?? manifest?.Session;
        if (session is null)
        {
            if (state != SessionArchiveState.Purged)
            {
                throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
            }
            return;
        }
        if (session.Id != id || manifest is not null && manifest.Session.Id != id)
        {
            throw new InvalidDataException("Archive session identity does not match its manifest.");
        }
        if (manifest is null)
        {
            var segments = await context.Collection<RecordingSegment>("segments").Find(x => x.SessionId == id).ToListAsync(ct);
            manifest = new() { Session = session, Segments = segments };
        }
        manifest.Session = session;
        if (state == SessionArchiveState.Purged && session.ArchiveState == SessionArchiveState.InTrash)
        {
            session.ArchivePurgedFromTrashAtUtc ??= DateTime.UtcNow;
        }
        session.ArchiveState = state;
        if (state == SessionArchiveState.Purged)
        {
            session.HasDanmu = false;
            session.EventSources = [];
        }
        await SessionManifestFiles.WriteAsync(path, manifest, ct);
        await RecordingSessionDocuments.ReplaceAsync(context, session, ct);
    }

    private void DeleteFile(string relativePath)
    {
        var path = MediaPaths.Resolve(paths.RecordsDirectory, relativePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private void DeleteSource(string source)
    {
        var relative = Path.Combine(source, "弹幕");
        var directory = MediaPaths.Resolve(paths.RecordsDirectory, relative);
        if (!Directory.Exists(directory))
        {
            return;
        }
        using var lease = EventArchiveReader.AcquireLease(directory);
        DeleteFile(Path.Combine(relative, "事件.jsonl"));
        DeleteFile(Path.Combine(relative, "事件.index.jsonl"));
    }

    private async Task<IReadOnlyCollection<string>> UnreferencedDirectoriesAsync(SessionArchivePurgeJournal journal, CancellationToken ct)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { journal.SessionId };
        var directories = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var relative in journal.SourceDirectories)
        {
            directories.TryAdd(MediaPaths.Resolve(paths.RecordsDirectory, relative), relative);
        }
        using var sessions = await Sessions.Find(x => x.Id != journal.SessionId).ToCursorAsync(ct);
        while (directories.Count > 0 && await sessions.MoveNextAsync(ct))
        {
            foreach (var session in sessions.Current)
            {
                ids.Add(session.Id);
                RemoveReferences(session);
            }
        }
        if (directories.Count > 0 && Directory.Exists(paths.RecordsDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(paths.RecordsDirectory, "场次.json", new EnumerationOptions
                     { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (SessionTrashService.CanReconcile(paths.RecordsDirectory, path))
                {
                    var manifest = await ReadAsync<SessionManifest>(path, ct);
                    if (ids.Add(manifest.Session.Id))
                    {
                        RemoveReferences(manifest.Session);
                    }
                }
            }
        }
        return directories.Values;

        void RemoveReferences(BroadcastSession session)
        {
            if (!session.IsHidden && !session.IsTrashed && session.ArchiveState != SessionArchiveState.Purged)
            {
                foreach (var directory in SessionArchiveMetadata.SourceDirectories(session))
                {
                    directories.Remove(MediaPaths.Resolve(paths.RecordsDirectory, directory));
                }
            }
        }
    }

    private static async Task<T> ReadAsync<T>(string path, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(input, JsonFiles.Options, ct)
            ?? throw new InvalidDataException("Invalid session archive deletion or manifest.");
    }
}
