using System.Text.Json;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Infrastructure.Storage;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

[Migration("0.6", "0.7")]
internal sealed class LiveArchiveMigration(ISettingsStore settingsStore, EventArchiveReader reader,
    ILogger<LiveArchiveMigration> logger) : IMigration
{
    private const int BATCH_SIZE = 128;
    private static readonly FilterDefinitionBuilder<BsonDocument> UserFilter = Builders<BsonDocument>.Filter;
    private static readonly FilterDefinition<BsonDocument> ExistingView = UserFilter.Ne("Role", "Admin") &
        UserFilter.Eq("Permissions", PermissionIds.VIEW_RECORDINGS);
    private static readonly FilterDefinition<BsonDocument> ExistingDownload = ExistingView &
        UserFilter.Eq("Permissions", PermissionIds.DOWNLOAD_RECORDINGS);

    public async Task PrepareAsync(MigrationContext context, CancellationToken ct)
    {
        if (context.InstallingSettings is { } installing)
        {
            AddArchiveDefaults(installing);
        }
        else
        {
            await settingsStore.UpdateAsync(AddArchiveDefaults, ct);
        }
    }

    public async Task MigrateAsync(MigrationContext context, CancellationToken ct)
    {
        var users = context.Database.GetCollection<BsonDocument>("users");
        var update = Builders<BsonDocument>.Update;
        await users.UpdateManyAsync(ExistingDownload & (UserFilter.Ne("Permissions", PermissionIds.VIEW_LIVE_ARCHIVES) |
            UserFilter.Ne("Permissions", PermissionIds.DOWNLOAD_LIVE_ARCHIVES)), update
            .AddToSetEach("Permissions", new[] { PermissionIds.VIEW_LIVE_ARCHIVES, PermissionIds.DOWNLOAD_LIVE_ARCHIVES })
            .Inc("SessionVersion", 1L), cancellationToken: ct);
        await users.UpdateManyAsync(ExistingView & UserFilter.Ne("Permissions", PermissionIds.VIEW_LIVE_ARCHIVES),
            update.AddToSet("Permissions", PermissionIds.VIEW_LIVE_ARCHIVES).Inc("SessionVersion", 1L),
            cancellationToken: ct);

        await using var libraryLock = await SessionLibraryLock.AcquireAsync(context.Paths.RecordsDirectory, ct);
        var mongo = new MigrationMongoContext(context.Database);
        await new SessionTrashService(mongo, settingsStore, context.Paths, reader).UpgradeLegacyUnderLibraryLockAsync(ct);

        var sessions = mongo.Collection<BroadcastSession>("sessions");
        var segments = mongo.Collection<RecordingSegment>("segments");
        while (true)
        {
            var filter = Builders<BroadcastSession>.Filter.Ne(x => x.EndedAtUtc, null) &
                Builders<BroadcastSession>.Filter.Nin(x => x.ArchiveState,
                    [SessionArchiveState.Available, SessionArchiveState.NotCaptured, SessionArchiveState.Purged, SessionArchiveState.Missing]);
            if (context.Checkpoint is { } checkpoint)
            {
                filter &= Builders<BroadcastSession>.Filter.Gt(x => x.Id, checkpoint);
            }
            var batch = await sessions.Find(filter).SortBy(x => x.Id).Limit(BATCH_SIZE).ToListAsync(ct);
            if (batch.Count == 0)
            {
                break;
            }
            foreach (var session in batch)
            {
                var path = MediaPaths.Resolve(context.Paths.RecordsDirectory, Path.Combine(session.DirectoryPath, "场次.json"));
                var manifest = File.Exists(path) ? await ReadManifestAsync(path, ct) : null;
                var current = await segments.Find(x => x.SessionId == session.Id && x.Revision == session.MediaRevision).ToListAsync(ct);
                if (current.Count == 0 && manifest is not null)
                {
                    current = manifest.Segments;
                }
                await SessionArchiveMetadata.CompleteAsync(session, current, context.Paths.RecordsDirectory, reader, ct);
                LogMissingArchive(session);
                if (manifest is not null)
                {
                    if (manifest.Session.Id != session.Id)
                    {
                        throw new InvalidDataException("Archive migration session identity does not match its manifest.");
                    }
                    CopyArchiveState(manifest.Session, session);
                    await SessionManifestFiles.WriteAsync(path, manifest, ct);
                }
                await sessions.UpdateOneAsync(x => x.Id == session.Id, Builders<BroadcastSession>.Update
                    .Set(x => x.MediaState, session.MediaState)
                    .Set(x => x.ArchiveState, session.ArchiveState)
                    .Set(x => x.ArchiveDurationMs, session.ArchiveDurationMs)
                    .Set(x => x.ArchiveAnalysisDurationMs, session.ArchiveAnalysisDurationMs)
                    .Set(x => x.ArchiveAnalysisGaps, session.ArchiveAnalysisGaps), cancellationToken: ct);
            }
            await context.SaveCheckpointAsync(batch[^1].Id, ct);
        }

        foreach (var path in Directory.EnumerateFiles(context.Paths.RecordsDirectory, "场次.json",
                     new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            if (!SessionTrashService.CanReconcile(context.Paths.RecordsDirectory, path))
            {
                continue;
            }
            var manifest = await ReadManifestAsync(path, ct);
            if (manifest is null)
            {
                continue;
            }
            if (manifest.Session.EndedAtUtc is not null && manifest.Session.ArchiveState == SessionArchiveState.Legacy)
            {
                await SessionArchiveMetadata.CompleteAsync(manifest.Session, manifest.Segments, context.Paths.RecordsDirectory, reader, ct);
                LogMissingArchive(manifest.Session);
                await SessionManifestFiles.WriteAsync(path, manifest, ct);
            }
            if (!await sessions.Find(row => row.Id == manifest.Session.Id).AnyAsync(ct))
            {
                await RestoreManifestAsync(mongo, manifest, ct);
            }
        }

        using var projections = await sessions.Find(x => x.GroupedSessionIds.Count > 0 && x.ProjectionReady)
            .Project(x => x.GroupedSessionIds).ToCursorAsync(ct);
        while (await projections.MoveNextAsync(ct))
        {
            var hidden = projections.Current.SelectMany(ids => ids).Distinct().ToArray();
            await sessions.UpdateManyAsync(Builders<BroadcastSession>.Filter.In(x => x.Id, hidden),
                Builders<BroadcastSession>.Update.Set(x => x.IsHidden, true), cancellationToken: ct);
        }
        await LegacyPlatformCollectionTargets.InitializeAsync(mongo, ct);
    }

    public async Task VerifyAsync(MigrationContext context, CancellationToken ct)
    {
        var users = context.Database.GetCollection<BsonDocument>("users");
        if (await users.Find((ExistingView & UserFilter.Ne("Permissions", PermissionIds.VIEW_LIVE_ARCHIVES)) |
            (ExistingDownload & UserFilter.Ne("Permissions", PermissionIds.DOWNLOAD_LIVE_ARCHIVES))).AnyAsync(ct))
        {
            throw new InvalidDataException("Archive permissions are missing from existing accounts.");
        }
    }

    private static void CopyArchiveState(BroadcastSession target, BroadcastSession source)
    {
        target.MediaState = source.MediaState;
        target.ArchiveState = source.ArchiveState;
        target.ArchiveDurationMs = source.ArchiveDurationMs;
        target.ArchiveAnalysisDurationMs = source.ArchiveAnalysisDurationMs;
        target.ArchiveAnalysisGaps = source.ArchiveAnalysisGaps;
    }

    private void LogMissingArchive(BroadcastSession session)
    {
        if (session.ArchiveState == SessionArchiveState.Missing)
        {
            logger.LogWarning("Event archive for session {SessionId} has no readable source at {Directory}.",
                session.Id, session.DirectoryPath);
        }
    }

    private static async Task RestoreManifestAsync(IMongoContext mongo, SessionManifest manifest, CancellationToken ct)
    {
        var session = manifest.Session;
        var captures = mongo.Collection<RecordingCaptureBinding>("recordingCaptureBindings");
        foreach (var capture in manifest.Captures)
        {
            await captures.ReplaceOneAsync(x => x.Id == capture.Id, capture, new ReplaceOptions { IsUpsert = true }, ct);
        }
        if (session.MediaState == SessionMediaState.Available)
        {
            var segments = mongo.Collection<RecordingSegment>("segments");
            foreach (var segment in manifest.Segments)
            {
                segment.AssetId = TranscodeAssetRegistry.AssetId(session, segment);
                await segments.ReplaceOneAsync(x => x.Id == segment.Id, segment, new ReplaceOptions { IsUpsert = true }, ct);
            }
        }
        await RecordingSessionDocuments.ReplaceAsync(mongo, session, ct);
    }

    private async Task<SessionManifest?> ReadManifestAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var input = File.OpenRead(path);
            var manifest = await JsonSerializer.DeserializeAsync<SessionManifest>(input, JsonFiles.Options, ct);
            return manifest ?? throw new JsonException("The recording manifest is empty.");
        }
        catch (JsonException error)
        {
            logger.LogWarning("Cannot restore recording manifest at {Path}: {Message}", path, error.Message);
            return null;
        }
    }

    private static ServerSettings AddArchiveDefaults(ServerSettings settings)
    {
        var permissions = settings.DefaultUserPermissions;
        if (permissions.Contains(PermissionIds.VIEW_RECORDINGS))
        {
            var updated = permissions.Append(PermissionIds.VIEW_LIVE_ARCHIVES);
            if (permissions.Contains(PermissionIds.DOWNLOAD_RECORDINGS))
            {
                updated = updated.Append(PermissionIds.DOWNLOAD_LIVE_ARCHIVES);
            }
            settings.DefaultUserPermissions = new(updated);
        }
        return settings;
    }
}
