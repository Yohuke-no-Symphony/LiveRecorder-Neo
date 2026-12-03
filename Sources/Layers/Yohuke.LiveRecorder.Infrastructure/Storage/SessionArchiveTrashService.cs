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

namespace Yohuke.LiveRecorder.Infrastructure.Storage;

/// <summary>独立回收场次档案，将事件源原位保留至彻底清除。</summary>
public sealed class SessionArchiveTrashService(IMongoContext context, IAppPaths paths, ISettingsStore settings,
    SessionArchivePurgeService purge)
{
    public const string KIND = "SessionArchive";
    private IMongoCollection<TrashEntry> Entries => context.Collection<TrashEntry>("trash");
    private string Root => MediaPaths.Resolve(paths.RecordsDirectory, Path.Combine(".work", "archive-trash"));

    /// <summary>将已结束场次的档案移入管理回收站。</summary>
    public async Task TrashAsync(string id, string ownerId, CancellationToken ct = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, ct);
        var session = await context.Collection<BroadcastSession>("sessions")
            .Find(row => row.Id == id && row.ProjectionReady && !row.IsHidden && !row.IsTrashed).FirstOrDefaultAsync(ct)
            ?? throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        var path = JournalPath(session.Id);
        if (File.Exists(path))
        {
            var existing = await ReadAsync(path, ct);
            if (existing.Entry.State == "Restoring")
            {
                throw new InfrastructureException(MessageCode.STORAGE_OPERATION_IN_PROGRESS, 409);
            }
            await ResumeAsync(existing, ct);
            return;
        }
        if (session.ArchiveState is SessionArchiveState.NotCaptured or SessionArchiveState.Purged or SessionArchiveState.InTrash ||
            session.ArchiveState == SessionArchiveState.Legacy && !session.HasDanmu)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_SESSION_NOT_FOUND, 404);
        }
        if (session.EndedAtUtc is null || session.State is "Recording" or "Waiting" or "Finalizing")
        {
            throw new InfrastructureException(MessageCode.LIBRARY_DELETE_RECORDING_ACTIVE, 409);
        }
        await LiveMarkerProjectionGuard.EnsureWritableAsync(paths.RecordsDirectory, id, ct);
        var entry = new TrashEntry
        {
            Kind = KIND,
            EntityId = "archive:" + id,
            SessionId = id,
            OwnerId = ownerId,
            Title = session.Title,
            OriginalRelativePath = session.DirectoryPath,
            RetainedInPlace = true,
            Bytes = GetBytes(session)
        };
        entry.PurgeAtUtc = TrashRetentionPolicy.GetPurgeAtUtc(entry, await settings.GetAsync(ct));
        var journal = new SessionArchiveTrashJournal { Entry = entry, OriginalState = session.ArchiveState };
        await SaveAsync(journal, ct);
        await ResumeAsync(journal, ct);
    }

    /// <summary>按该次回收操作恢复原档案状态。</summary>
    public Task RestoreAsync(TrashEntry entry, CancellationToken ct = default)
    {
        return ChangeAsync(entry, "Restoring", ct);
    }

    /// <summary>持久化彻底清除意图，释放不再被引用的归档文件。</summary>
    public Task PurgeAsync(TrashEntry entry, CancellationToken ct = default)
    {
        return ChangeAsync(entry, "Purging", ct);
    }

    private async Task ChangeAsync(TrashEntry entry, string state, CancellationToken ct)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, ct);
        if (entry.Kind != KIND || entry.SessionId is null)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_TRASH_NOT_FOUND, 404);
        }
        var path = JournalPath(entry.SessionId);
        if (!File.Exists(path))
        {
            return;
        }
        var journal = await ReadAsync(path, ct);
        if (journal.Entry.Id != entry.Id)
        {
            return;
        }
        if (journal.Entry.State is "Purging" or "Restoring" && journal.Entry.State != state)
        {
            throw new InfrastructureException(MessageCode.STORAGE_OPERATION_IN_PROGRESS, 409);
        }
        journal.Entry.State = state;
        await SaveAsync(journal, ct);
        await ResumeAsync(journal, ct);
    }

    /// <summary>恢复中断的档案操作，并清理达到回收期限的场次。</summary>
    public async Task MaintainAsync(CancellationToken ct = default)
    {
        await using var libraryLock = await SessionLibraryLock.AcquireAsync(paths.RecordsDirectory, ct);
        if (!Directory.Exists(Root))
        {
            return;
        }
        var currentSettings = await settings.GetAsync(ct);
        foreach (var path in Directory.EnumerateFiles(Root, "*.json"))
        {
            var journal = await ReadAsync(path, ct);
            if (journal.Entry.State == "Active")
            {
                var deadline = TrashRetentionPolicy.GetPurgeAtUtc(journal.Entry, currentSettings);
                if (deadline <= DateTime.UtcNow)
                {
                    journal.Entry.State = "Purging";
                }
                else if (deadline == journal.Entry.PurgeAtUtc && await Entries.Find(x => x.Id == journal.Entry.Id).AnyAsync(ct))
                {
                    continue;
                }
                journal.Entry.PurgeAtUtc = deadline;
                await SaveAsync(journal, ct);
            }
            await ResumeAsync(journal, ct);
        }
    }

    private async Task ResumeAsync(SessionArchiveTrashJournal journal, CancellationToken ct)
    {
        var entry = journal.Entry;
        var id = entry.SessionId!;
        switch (entry.State)
        {
            case "Pending":
                await purge.SetArchiveStateAsync(id, entry.OriginalRelativePath, SessionArchiveState.InTrash, ct);
                entry.State = "Active";
                await SaveAsync(journal, ct);
                return;
            case "Active":
                return;
            case "Restoring":
                await purge.SetArchiveStateAsync(id, entry.OriginalRelativePath, journal.OriginalState, ct);
                break;
            case "Purging":
                await purge.PurgeUnderLibraryLockAsync(id, ct);
                break;
            default:
                throw new InvalidDataException("Invalid archive trash operation.");
        }
        await Entries.DeleteOneAsync(x => x.Id == entry.Id && x.Kind == KIND, ct);
        File.Delete(JournalPath(id));
    }

    internal static bool HasIntent(string recordsRoot, string sessionId)
    {
        return File.Exists(ResolveJournalPath(recordsRoot, sessionId));
    }

    private string JournalPath(string id) => ResolveJournalPath(paths.RecordsDirectory, id);

    private static string ResolveJournalPath(string recordsRoot, string id) =>
        MediaPaths.Resolve(MediaPaths.Resolve(recordsRoot, Path.Combine(".work", "archive-trash")), id + ".json");

    private async Task SaveAsync(SessionArchiveTrashJournal journal, CancellationToken ct)
    {
        await JsonFiles.WriteAsync(JournalPath(journal.Entry.SessionId!), journal, ct);
        await Entries.ReplaceOneAsync(x => x.Id == journal.Entry.Id, journal.Entry, new ReplaceOptions { IsUpsert = true }, ct);
    }

    private static async Task<SessionArchiveTrashJournal> ReadAsync(string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<SessionArchiveTrashJournal>(file, JsonFiles.Options, ct)
            ?? throw new InvalidDataException("Invalid archive trash journal.");
    }

    private long GetBytes(BroadcastSession session)
    {
        var files = SessionArchiveMetadata.SourceDirectories(session)
            .SelectMany(directory => new[] { Path.Combine(directory, "弹幕", "事件.jsonl"), Path.Combine(directory, "弹幕", "事件.index.jsonl") })
            .Append(Path.Combine(session.DirectoryPath, "分析", "summary.json"))
            .Append(Path.Combine(session.DirectoryPath, "分析", "timeline.json"));
        return files.Select(path => MediaPaths.Resolve(paths.RecordsDirectory, path))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(path => new FileInfo(path)).Where(file => file.Exists).Sum(file => file.Length);
    }
}
