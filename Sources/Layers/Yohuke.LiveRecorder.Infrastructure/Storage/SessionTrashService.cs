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
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Storage;

/// <summary>使用可恢复日志回收录像媒体和媒体索引，独立保留直播数据。</summary>
public sealed class SessionTrashService(IMongoContext context, ISettingsStore settingsStore, IAppPaths paths,
    EventArchiveReader? eventReader = null)
{
    private const string JOURNAL_NAME = "session-entry.json";
    private IMongoCollection<TrashEntry> Entries => context.Collection<TrashEntry>("trash");
    private IMongoCollection<BroadcastSession> Sessions => context.Collection<BroadcastSession>("sessions");
    private IMongoCollection<RecordingSegment> Segments => context.Collection<RecordingSegment>("segments");
    private TranscodeLifecycle Transcodes => new(context, paths);

    /// <summary>将已结束且没有活动作业的录像移入回收站。</summary>
    public async Task TrashAsync(string id, string ownerId, CancellationToken cancellationToken = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        await TrashCoreAsync(id, ownerId, false, cancellationToken);
    }

    /// <summary>更新录像的永久保留标记，取消时从当前时间重新计时。</summary>
    public async Task<BroadcastSession> SetPermanentAsync(string id, bool isPermanent, CancellationToken cancellationToken = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        var session = await RequireSessionAsync(id, cancellationToken);
        if (session.MediaState != SessionMediaState.Available || session.IsTrashed)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }

        if (await FindJournalAsync(id, cancellationToken) is not null ||
            await Entries.Find(x => x.EntityId == id && x.Kind == "Session").AnyAsync(cancellationToken))
        {
            throw new InfrastructureException(MessageCode.STORAGE_OPERATION_IN_PROGRESS, 409);
        }

        var segments = await Segments.Find(x => x.SessionId == id).ToListAsync(cancellationToken);
        var persisted = await SessionManifestFiles.SetPermanentAsync(new() { Session = session, Segments = segments },
            ResolveDirectory(session.DirectoryPath), isPermanent, cancellationToken);
        await Sessions.UpdateOneAsync(x => x.Id == id,
            Builders<BroadcastSession>.Update.Set(x => x.IsPermanent, persisted.IsPermanent)
                .Set(x => x.RetentionStartedAtUtc, persisted.RetentionStartedAtUtc), cancellationToken: cancellationToken);
        session.IsPermanent = persisted.IsPermanent;
        session.RetentionStartedAtUtc = persisted.RetentionStartedAtUtc;
        return session;
    }

    /// <summary>恢复当前录像回收条目，重新开始自动回收期限。</summary>
    public async Task RestoreAsync(TrashEntry entry, CancellationToken cancellationToken = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        if (!await Entries.Find(x => x.Id == entry.Id && x.Kind == "Session").AnyAsync(cancellationToken))
        {
            return;
        }

        var journal = await ReadJournalAsync(JournalPath(entry.Id), cancellationToken);
        if (journal.Entry.State == "Purging")
        {
            throw new InfrastructureException(MessageCode.STORAGE_PURGING, 409);
        }

        await ConvertLegacyAsync(journal, cancellationToken);
        if (journal.Entry.State is "Pending" or "Moving")
        {
            await CompleteMoveAsync(journal, cancellationToken);
        }
        await CompleteRestoreAsync(journal, cancellationToken);
    }

    /// <summary>彻底清理当前录像的回收文件，保留仍可恢复或仍有引用的资产。</summary>
    public async Task PurgeAsync(TrashEntry entry, CancellationToken cancellationToken = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        if (!await Entries.Find(x => x.Id == entry.Id && x.Kind == "Session").AnyAsync(cancellationToken))
        {
            return;
        }

        var journal = await ReadJournalAsync(JournalPath(entry.Id), cancellationToken);
        await ConvertLegacyAsync(journal, cancellationToken);
        await ResumeAsync(journal, true, cancellationToken);
    }

    /// <summary>恢复中断操作并处理达到录像或回收保留期限的条目。</summary>
    public async Task MaintainAsync(CancellationToken cancellationToken = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, cancellationToken);
        var settings = await settingsStore.GetAsync(cancellationToken);
        foreach (var path in JournalPaths())
        {
            try
            {
                var journal = await ReadJournalAsync(path, cancellationToken);
                await ConvertLegacyAsync(journal, cancellationToken);
                var purgeAt = TrashRetentionPolicy.GetPurgeAtUtc(journal.Entry, settings);
                if (journal.Entry.PurgeAtUtc != purgeAt)
                {
                    journal.Entry.PurgeAtUtc = purgeAt;
                    await PersistAsync(journal, cancellationToken);
                }
                await ResumeAsync(journal, purgeAt <= DateTime.UtcNow, cancellationToken);
            }
            catch (InfrastructureException error) when (error.StatusCode is 409 or 410)
            {
            }
        }

        if (settings.RecordingRetentionDays <= 0)
        {
            return;
        }

        var deadline = DateTime.UtcNow.AddDays(-settings.RecordingRetentionDays);
        var filter = Builders<BroadcastSession>.Filter.Where(x => !x.IsTrashed && !x.IsHidden && x.ProjectionReady &&
            x.EndedAtUtc != null && x.EndedAtUtc <= deadline &&
            (x.RetentionStartedAtUtc == null || x.RetentionStartedAtUtc <= deadline)) &
            Builders<BroadcastSession>.Filter.Ne(x => x.IsPermanent, true) &
            Builders<BroadcastSession>.Filter.Nin(x => x.MediaState,
                [SessionMediaState.None, SessionMediaState.InTrash, SessionMediaState.Purged]);
        var expired = await Sessions.Find(filter).Project(x => x.Id).ToListAsync(cancellationToken);
        foreach (var id in expired)
        {
            try
            {
                await TrashCoreAsync(id, "", true, cancellationToken);
            }
            catch (InfrastructureException error) when (error.StatusCode is 404 or 409 or 410)
            {
            }
        }
    }

    internal async Task UpgradeLegacyUnderLibraryLockAsync(CancellationToken cancellationToken)
    {
        foreach (var path in JournalPaths())
        {
            var journal = await ReadJournalAsync(path, cancellationToken);
            await ConvertLegacyAsync(journal, cancellationToken);
            try
            {
                await ResumeAsync(journal, false, cancellationToken);
            }
            catch (InfrastructureException error) when (journal.Entry.State == "Pending" && error.StatusCode == 409)
            {
                // A queued media operation can finish after startup, before maintenance retries this intent.
            }
        }
    }

    /// <summary>启动重建只扫描正式清单，跳过回收和操作日志目录。</summary>
    public static bool CanReconcile(string recordsRoot, string manifestPath)
    {
        var relative = Path.GetRelativePath(recordsRoot, manifestPath);
        var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first is not (".trash" or ".work");
    }

    private async Task TrashCoreAsync(string id, string ownerId, bool expiredOnly, CancellationToken ct)
    {
        var existing = await FindJournalAsync(id, ct);
        if (existing is not null)
        {
            await ConvertLegacyAsync(existing, ct);
            await ResumeAsync(existing, false, ct);
            return;
        }

        var session = await RequireSessionAsync(id, ct);
        if (session.MediaState != SessionMediaState.Available || session.IsTrashed)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }

        var settings = await settingsStore.GetAsync(ct);
        if (expiredOnly)
        {
            var persisted = await ReadManifestAsync(session.DirectoryPath, ct);
            if (persisted is not null)
            {
                session.IsPermanent = persisted.Session.IsPermanent;
                session.RetentionStartedAtUtc = persisted.Session.RetentionStartedAtUtc;
                await Sessions.UpdateOneAsync(x => x.Id == id, Builders<BroadcastSession>.Update
                    .Set(x => x.IsPermanent, session.IsPermanent).Set(x => x.RetentionStartedAtUtc, session.RetentionStartedAtUtc),
                    cancellationToken: ct);
            }
            if (!SessionRetentionPolicy.IsExpired(session, settings, DateTime.UtcNow))
            {
                return;
            }
        }

        var segments = await Segments.Find(x => x.SessionId == id).ToListAsync(ct);
        await EnsureEditableAsync(session, segments, ct);
        var entry = new TrashEntry
        {
            Kind = "Session",
            OwnerId = ownerId,
            EntityId = session.Id,
            Title = session.Title,
            OriginalRelativePath = session.DirectoryPath
        };
        entry.PurgeAtUtc = TrashRetentionPolicy.GetPurgeAtUtc(entry, settings);
        entry.TrashRelativePath = Path.Combine(".trash", entry.Id, "recording");
        var journal = new SessionTrashJournal
        {
            Entry = entry, Manifest = new() { Session = session, Segments = segments }, MediaFiles = []
        };
        await Entries.Indexes.CreateOneAsync(new CreateIndexModel<TrashEntry>(
            Builders<TrashEntry>.IndexKeys.Ascending(x => x.EntityId),
            new CreateIndexOptions { Name = "trash_entity_unique", Unique = true }), cancellationToken: ct);
        await PersistAsync(journal, ct);
        await CompleteMoveAsync(journal, ct);
    }

    private async Task ResumeAsync(SessionTrashJournal journal, bool purge, CancellationToken ct)
    {
        if (journal.Entry.State is "Restoring" or "Restored")
        {
            await CompleteRestoreAsync(journal, ct);
            return;
        }

        if (journal.Entry.State != "Purging")
        {
            await CompleteMoveAsync(journal, ct);
        }
        if (purge || journal.PurgeRequested || journal.Entry.State == "Purging")
        {
            await CompletePurgeAsync(journal, ct);
        }
    }

    private async Task EnsureEditableAsync(BroadcastSession session, List<RecordingSegment> segments, CancellationToken ct)
    {
        await SessionSegmentTrashFiles.EnsureNoPendingAsync(paths.RecordsDirectory, session.Id, ct);
        await LiveMarkerProjectionGuard.EnsureWritableAsync(paths.RecordsDirectory, session.Id, ct);
        if (session.IsHidden || !session.ProjectionReady)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_DELETE_NOT_EDITABLE, 409);
        }
        if (session.EndedAtUtc is null || session.State == "Recording" || segments.Any(segment => !segment.IsClosed))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_DELETE_RECORDING_ACTIVE, 409);
        }
        if (await context.Collection<MediaJob>("jobs").Find(x => x.SessionId == session.Id &&
            (x.State == "Queued" || x.State == "Running" || x.State == "Publishing")).AnyAsync(ct))
        {
            throw new InfrastructureException(MessageCode.LIBRARY_DELETE_JOB_ACTIVE, 409);
        }
    }

    private async Task PlanFilesAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        var session = journal.Manifest.Session;
        var segments = journal.Manifest.Segments;
        var references = await new MediaFileReferenceService(context, paths).GetReferencedFilesAsync(
            segments.Select(segment => segment.Id).ToArray(), journal.Entry.Id, ct);
        var original = ResolveDirectory(session.DirectoryPath);
        var files = new List<SessionMediaTrashFile>();
        var mediaPaths = segments.SelectMany(segment => new[]
        {
            segment.RootRelativePath ?? Path.Combine(session.DirectoryPath, segment.RelativePath),
            segment.RootIndexRelativePath ?? (string.IsNullOrEmpty(segment.IndexRelativePath)
                ? null : Path.Combine(session.DirectoryPath, segment.IndexRelativePath))
        }).OfType<string>().Select(path => MediaPaths.Resolve(paths.RecordsDirectory, path)).Distinct(references.Comparer);
        foreach (var path in mediaPaths.Where(File.Exists))
        {
            var relative = Path.GetRelativePath(paths.RecordsDirectory, path);
            var local = Path.GetRelativePath(original, path);
            var outside = local == ".." || local.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            var destination = outside
                ? Path.Combine(".trash", journal.Entry.Id, "shared-recording", relative)
                : Path.Combine(journal.Entry.TrashRelativePath, local);
            files.Add(new()
            {
                OriginalRelativePath = relative,
                TrashRelativePath = destination,
                RetainedInPlace = references.Contains(path)
            });
        }
        journal.MediaFiles = files;
        journal.Entry.RetainedInPlace = files.Any(file => file.RetainedInPlace);
        journal.Entry.Bytes = segments.Where(x => x.Revision == session.MediaRevision).Sum(x => x.CommittedBytes);
    }

    private async Task CompleteMoveAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        var entry = journal.Entry;
        var id = entry.EntityId;
        if (entry.State == "Active")
        {
            if (!await Sessions.Find(x => x.Id == id && x.MediaState == SessionMediaState.InTrash).AnyAsync(ct))
            {
                await SaveStateAsync(journal, SessionMediaState.InTrash, ct);
            }
            await Entries.ReplaceOneAsync(x => x.Id == entry.Id, entry, new ReplaceOptions { IsUpsert = true }, ct);
            return;
        }

        if (entry.State == "Pending")
        {
            var latest = await Sessions.Find(x => x.Id == id).FirstOrDefaultAsync(ct);
            if (latest is { MediaState: SessionMediaState.Available, IsTrashed: false })
            {
                journal.Manifest.Session = latest;
                journal.Manifest.Segments = await Segments.Find(x => x.SessionId == id).ToListAsync(ct);
                await EnsureEditableAsync(latest, journal.Manifest.Segments, ct);
            }

            await PlanFilesAsync(journal, ct);
            await SaveArchiveMetadataAsync(journal.Manifest, ct);
            entry.State = "Moving";
            await PersistAsync(journal, ct);
        }

        await MarkDirtyAsync(journal, ct);
        await SaveStateAsync(journal, SessionMediaState.InTrash, ct);
        foreach (var file in journal.MediaFiles!.Where(file => !file.RetainedInPlace))
        {
            MoveFile(file.OriginalRelativePath, file.TrashRelativePath);
        }

        entry.State = "Active";
        await PersistAsync(journal, ct);
        await Transcodes.ReconcileUnderLibraryLockAsync(ct, AssetIds(journal));
    }

    private async Task CompleteRestoreAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        var entry = journal.Entry;
        if (entry.State == "Restored")
        {
            await FinishAsync(journal, ct);
            return;
        }

        var resuming = entry.State == "Restoring";
        var files = journal.MediaFiles!;
        foreach (var file in files)
        {
            var original = MediaPaths.Resolve(paths.RecordsDirectory, file.OriginalRelativePath);
            var trash = MediaPaths.Resolve(paths.RecordsDirectory, file.TrashRelativePath);
            if (file.RetainedInPlace)
            {
                if (!File.Exists(original))
                {
                    throw new InfrastructureException(MessageCode.STORAGE_TRASH_FILE_MISSING, 410);
                }
                continue;
            }
            if (File.Exists(original) && (!resuming || File.Exists(trash)))
            {
                throw new InfrastructureException(MessageCode.STORAGE_RESTORE_DESTINATION_EXISTS, 409);
            }
            if (!File.Exists(original) && !File.Exists(trash))
            {
                throw new InfrastructureException(MessageCode.STORAGE_TRASH_FILE_MISSING, 410);
            }
        }

        await MarkDirtyAsync(journal, ct);
        if (!resuming)
        {
            journal.Manifest.Session.RetentionStartedAtUtc = DateTime.UtcNow;
        }
        entry.State = "Restoring";
        await PersistAsync(journal, ct);
        foreach (var file in files.Where(file => !file.RetainedInPlace))
        {
            MoveFile(file.TrashRelativePath, file.OriginalRelativePath);
        }

        await SaveStateAsync(journal, SessionMediaState.Available, ct);
        entry.State = "Restored";
        await PersistAsync(journal, ct);
        await FinishAsync(journal, ct);
    }

    private async Task CompletePurgeAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        var entry = journal.Entry;
        await SessionSegmentTrashFiles.EnsureNoEntriesAsync(paths.RecordsDirectory, entry.EntityId, ct);
        await MarkDirtyAsync(journal, ct);
        entry.State = "Purging";
        await PersistAsync(journal, ct);

        var references = await new MediaFileReferenceService(context, paths).GetReferencedFilesAsync(
            journal.Manifest.Segments.Select(segment => segment.Id).ToArray(), entry.Id, ct);
        foreach (var file in journal.MediaFiles!)
        {
            var path = MediaPaths.Resolve(paths.RecordsDirectory,
                file.RetainedInPlace ? file.OriginalRelativePath : file.TrashRelativePath);
            if (!references.Contains(path))
            {
                File.Delete(path);
            }
        }

        await SaveStateAsync(journal, SessionMediaState.Purged, ct);
        await FinishAsync(journal, ct);
    }

    private async Task ConvertLegacyAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        if (journal.MediaFiles is not null)
        {
            return;
        }

        var entry = journal.Entry;
        var source = ResolveDirectory(entry.OriginalRelativePath);
        var trash = ResolveDirectory(entry.TrashRelativePath);
        if (Directory.Exists(trash))
        {
            if (Directory.Exists(source))
            {
                throw new InfrastructureException(MessageCode.STORAGE_TRASH_PATH_CONFLICT, 409);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Directory.Move(trash, source);
        }

        var session = journal.Manifest.Session;
        session.IsTrashed = false;
        await SaveArchiveMetadataAsync(journal.Manifest, ct);
        await PlanFilesAsync(journal, ct);
        var oldState = entry.State;
        journal.PurgeRequested = oldState == "Purging";
        if (oldState is "Moving" or "Active" or "Purging")
        {
            entry.State = "Moving";
        }
        else if (oldState is "Restoring" or "Restored")
        {
            foreach (var file in journal.MediaFiles!)
            {
                file.RetainedInPlace = true;
            }
        }

        await PersistAsync(journal, ct);
        if (oldState == "Restored")
        {
            await SaveStateAsync(journal, SessionMediaState.Available, ct);
        }
    }

    private async Task SaveStateAsync(SessionTrashJournal journal, SessionMediaState state, CancellationToken ct)
    {
        var snapshot = journal.Manifest.Session;
        var stored = await ReadManifestAsync(snapshot.DirectoryPath, ct);
        if (stored is not null && stored.Session.Id != snapshot.Id)
        {
            throw new InvalidDataException("Media retention session identity does not match its manifest.");
        }
        var current = await Sessions.Find(x => x.Id == snapshot.Id).FirstOrDefaultAsync(ct);
        var session = current ?? stored?.Session ?? snapshot;
        if (stored?.Session.ArchiveState == SessionArchiveState.InTrash)
        {
            session.ArchiveState = SessionArchiveState.InTrash;
        }
        if (stored?.Session.ArchiveState == SessionArchiveState.Purged)
        {
            session.ArchiveState = SessionArchiveState.Purged;
            session.ArchivePurgedFromTrashAtUtc ??= stored.Session.ArchivePurgedFromTrashAtUtc;
            session.EventSources = [];
            session.HasDanmu = false;
        }
        var restore = state == SessionMediaState.Available;
        var segments = state == SessionMediaState.Purged ? [] : journal.Manifest.Segments;
        session.ArchiveState = session.ArchiveState == SessionArchiveState.Legacy && snapshot.ArchiveState != SessionArchiveState.InTrash
            ? snapshot.ArchiveState : session.ArchiveState;
        session.ArchiveDurationMs = snapshot.ArchiveDurationMs ?? session.ArchiveDurationMs;
        session.ArchiveAnalysisDurationMs = snapshot.ArchiveAnalysisDurationMs ?? session.ArchiveAnalysisDurationMs;
        session.ArchiveAnalysisGaps = snapshot.ArchiveAnalysisGaps ?? session.ArchiveAnalysisGaps;
        session.MediaState = state;
        session.IsTrashed = false;
        session.TotalBytes = restore ? segments.Where(x => x.Revision == session.MediaRevision).Sum(x => x.CommittedBytes) : 0;
        if (restore)
        {
            session.RetentionStartedAtUtc = snapshot.RetentionStartedAtUtc;
        }

        foreach (var segment in segments)
        {
            segment.AssetId = TranscodeAssetRegistry.AssetId(session, segment);
            await Segments.ReplaceOneAsync(x => x.Id == segment.Id, segment, new ReplaceOptions { IsUpsert = true }, ct);
        }
        var manifest = new SessionManifest { Session = session, Segments = restore ? segments : [],
            Captures = stored?.Captures ?? journal.Manifest.Captures };
        await SessionManifestFiles.WriteAsync(ManifestPath(session.DirectoryPath), manifest, !restore, ct);
        await RecordingSessionDocuments.ReplaceAsync(context, session, ct);
        if (state == SessionMediaState.Purged)
        {
            await Segments.DeleteManyAsync(x => x.SessionId == session.Id, ct);
        }
        await context.Collection<RecordingSessionReceipt>("recordingSessions").UpdateManyAsync(
            x => x.Id == session.Id || x.Descriptor.LogicalSessionId == session.Id,
            Builders<RecordingSessionReceipt>.Update.Set(x => x.Retired, !restore), cancellationToken: ct);

        journal.Manifest.Session = session;
    }

    private async Task<BroadcastSession> RequireSessionAsync(string id, CancellationToken ct)
    {
        return await Sessions.Find(x => x.Id == id && !x.IsHidden && x.ProjectionReady).FirstOrDefaultAsync(ct)
            ?? throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
    }

    private void MoveFile(string from, string to)
    {
        var source = MediaPaths.Resolve(paths.RecordsDirectory, from);
        var destination = MediaPaths.Resolve(paths.RecordsDirectory, to);
        if (File.Exists(source))
        {
            if (File.Exists(destination))
            {
                throw new InfrastructureException(MessageCode.STORAGE_TRASH_PATH_CONFLICT, 409);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(source, destination);
        }
    }

    private async Task PersistAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        await JsonFiles.WriteAsync(JournalPath(journal.Entry.Id), journal, ct);
        await Entries.ReplaceOneAsync(x => x.Id == journal.Entry.Id, journal.Entry, new ReplaceOptions { IsUpsert = true }, ct);
    }

    private async Task FinishAsync(SessionTrashJournal journal, CancellationToken ct)
    {
        await Entries.DeleteOneAsync(x => x.Id == journal.Entry.Id && x.Kind == "Session", ct);
        var directory = Path.GetDirectoryName(JournalPath(journal.Entry.Id))!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
        await Transcodes.ReconcileUnderLibraryLockAsync(ct, AssetIds(journal));
    }

    private Task MarkDirtyAsync(SessionTrashJournal journal, CancellationToken ct) =>
        Transcodes.MarkDirtyAsync(AssetIds(journal), ct);

    private async Task SaveArchiveMetadataAsync(SessionManifest manifest, CancellationToken ct)
    {
        using var fallback = eventReader is null ? new EventArchiveReader() : null;
        await SessionArchiveMetadata.CompleteAsync(manifest.Session, manifest.Segments, paths.RecordsDirectory,
            eventReader ?? fallback!, ct);
    }

    private static string[] AssetIds(SessionTrashJournal journal) => journal.Manifest.Segments
        .Select(segment => TranscodeAssetRegistry.AssetId(journal.Manifest.Session, segment)).Distinct().ToArray();

    private string ResolveDirectory(string relative)
    {
        var directory = MediaPaths.Resolve(paths.RecordsDirectory, relative);
        if (Directory.Exists(directory) && new DirectoryInfo(directory).LinkTarget is not null)
        {
            throw new InfrastructureException(MessageCode.PATH_MEDIA_DIRECTORY_SYMLINK);
        }
        return directory;
    }

    private IEnumerable<string> JournalPaths()
    {
        var root = MediaPaths.Resolve(paths.RecordsDirectory, ".trash");
        return Directory.Exists(root) ? Directory.EnumerateDirectories(root)
            .Select(directory => JournalPath(Path.GetFileName(directory))).Where(File.Exists) : [];
    }

    private string JournalPath(string id) => MediaPaths.Resolve(paths.RecordsDirectory, Path.Combine(".trash", id, JOURNAL_NAME));

    private string ManifestPath(string directory) => Path.Combine(ResolveDirectory(directory), "场次.json");

    private async Task<SessionManifest?> ReadManifestAsync(string directory, CancellationToken ct)
    {
        var path = ManifestPath(directory);
        if (!File.Exists(path))
        {
            return null;
        }
        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<SessionManifest>(input, JsonFiles.Options, ct)
            ?? throw new InvalidDataException("Invalid recording manifest.");
    }

    private async Task<SessionTrashJournal?> FindJournalAsync(string id, CancellationToken ct)
    {
        foreach (var path in JournalPaths())
        {
            var journal = await ReadJournalAsync(path, ct);
            if (journal.Entry.EntityId == id)
            {
                return journal;
            }
        }
        return null;
    }

    private static async Task<SessionTrashJournal> ReadJournalAsync(string path, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<SessionTrashJournal>(input, JsonFiles.Options, ct)
            ?? throw new InvalidDataException("Invalid session trash journal.");
    }
}
