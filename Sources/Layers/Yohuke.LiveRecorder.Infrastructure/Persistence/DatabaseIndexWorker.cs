using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence;

/// <summary>幂等建立管理集合索引，不为弹幕创建数据库集合。</summary>
public sealed class DatabaseIndexWorker(IMongoContext context, IBootstrapStore bootstrap, ILogger<DatabaseIndexWorker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (bootstrap.IsReady)
                {
                    var comments = Builders<VideoCommentVersion>.IndexKeys;
                    await context.Collection<VideoCommentVersion>(VideoCommentVersion.COLLECTION).Indexes.CreateManyAsync(
                    [
                        new(comments.Ascending(row => row.Comment.StreamerId).Ascending(row => row.Comment.Bvid)
                            .Ascending(row => row.Comment.Rpid).Descending(row => row.Comment.ObservedAtUtc)),
                        new(comments.Ascending(row => row.Comment.StreamerId).Ascending(row => row.Comment.Bvid)
                            .Ascending(row => row.Comment.RootRpid).Descending(row => row.Comment.PublishedAtUtc)),
                        new(comments.Ascending(row => row.Comment.StreamerId).Ascending(row => row.Comment.RootRpid)
                            .Ascending(row => row.Comment.Bvid).Ascending(row => row.CreatedAtUtc)),
                        new(comments.Ascending(row => row.Comment.Uid).Descending(row => row.Comment.PublishedAtUtc)),
                        new(comments.Ascending(row => row.Comment.Rpid))
                    ], stoppingToken);
                    var authors = Builders<VideoCommentAuthorAlias>.IndexKeys;
                    await context.Collection<VideoCommentAuthorAlias>(VideoCommentAuthorAlias.COLLECTION).Indexes.CreateManyAsync(
                    [
                        new(authors.Ascending(row => row.Terms).Ascending(row => row.FirstVisibleAtUtc)),
                        new(authors.Ascending(row => row.Uid).Ascending(row => row.Name).Ascending(row => row.FirstVisibleAtUtc)),
                        new(authors.Ascending(row => row.StreamerId).Ascending(row => row.FirstVisibleAtUtc))
                    ], stoppingToken);
                    await context.Collection<AgentConversation>("agent_conversations").Indexes.CreateManyAsync(
                    [
                        new(Builders<AgentConversation>.IndexKeys.Ascending(c => c.OwnerId).Ascending(c => c.Deleted).Descending(c => c.UpdatedAtUtc).Descending(c => c.Id)),
                        new(Builders<AgentConversation>.IndexKeys.Ascending(c => c.OwnerId).Ascending(c => c.JoinedShareId),
                            new CreateIndexOptions<AgentConversation>
                            {
                                Unique = true,
                                PartialFilterExpression = Builders<AgentConversation>.Filter.Type(c => c.JoinedShareId, BsonType.String) &
                                    Builders<AgentConversation>.Filter.Eq(c => c.Deleted, false)
                            })
                    ], stoppingToken);
                    await context.Collection<AgentTurn>("agent_turns").Indexes.CreateManyAsync([
                        new(Builders<AgentTurn>.IndexKeys.Ascending(t => t.OwnerId).Ascending(t => t.CreatedAtUtc)),
                        new(Builders<AgentTurn>.IndexKeys.Ascending(t => t.ConversationId).Ascending(t => t.CreatedAtUtc).Ascending(t => t.Id)),
                        new(Builders<AgentTurn>.IndexKeys.Ascending(t => t.State).Ascending(t => t.CreatedAtUtc).Ascending(t => t.Id))], stoppingToken);
                    await context.Collection<AgentSourceSnapshot>("agent_source_snapshots").Indexes.CreateOneAsync(new CreateIndexModel<AgentSourceSnapshot>(
                        Builders<AgentSourceSnapshot>.IndexKeys.Ascending(s => s.OwnerId).Ascending(s => s.AsOfUtc)), cancellationToken: stoppingToken);
                    await context.Collection<AgentArtifact>("agent_artifacts").Indexes.CreateOneAsync(new CreateIndexModel<AgentArtifact>(
                        Builders<AgentArtifact>.IndexKeys.Ascending(a => a.ConversationId).Ascending(a => a.CreatedAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<AgentConversationShare>("agent_shares").Indexes.CreateManyAsync(
                    [
                        new(Builders<AgentConversationShare>.IndexKeys.Ascending(s => s.ConversationId).Descending(s => s.PublishedAtUtc).Descending(s => s.Id)),
                        new(Builders<AgentConversationShare>.IndexKeys.Ascending(s => s.Token), new CreateIndexOptions<AgentConversationShare>
                        {
                            Unique = true,
                            PartialFilterExpression = Builders<AgentConversationShare>.Filter.Type(s => s.Token, BsonType.String)
                        })
                    ], stoppingToken);
                    await context.Collection<AgentSharedTurn>("agent_shared_turns").Indexes.CreateManyAsync([
                        new(Builders<AgentSharedTurn>.IndexKeys.Ascending(t => t.ShareId).Ascending(t => t.Revision).Descending(t => t.CreatedAtUtc).Descending(t => t.Id)),
                        new(Builders<AgentSharedTurn>.IndexKeys.Ascending(t => t.ConversationId))], stoppingToken);
                    await new AiAudienceToolReceiptStore(context).EnsureIndexesAsync(stoppingToken);
                    await context.Collection<Streamer>("streamers").Indexes.CreateOneAsync(new CreateIndexModel<Streamer>(Builders<Streamer>.IndexKeys.Ascending(x => x.RoomId), new CreateIndexOptions { Unique = true, Name = "room_unique" }), cancellationToken: stoppingToken);
                    await context.Collection<BroadcastSession>("sessions").Indexes.CreateOneAsync(new CreateIndexModel<BroadcastSession>(Builders<BroadcastSession>.IndexKeys.Ascending(x => x.StreamerId).Descending(x => x.CreatedAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<BroadcastSession>("sessions").Indexes.CreateOneAsync(new CreateIndexModel<BroadcastSession>(
                        Builders<BroadcastSession>.IndexKeys.Descending(value => value.EndedAtUtc), new CreateIndexOptions { Name = "operations_analytics_recent_sessions" }),
                        cancellationToken: stoppingToken);
                    await context.Collection<BroadcastSession>("sessions").Indexes.CreateOneAsync(new CreateIndexModel<BroadcastSession>(
                        Builders<BroadcastSession>.IndexKeys.Ascending(value => value.RoomId).Descending(value => value.EndedAtUtc),
                        new CreateIndexOptions { Name = "operations_analytics_room_sessions" }), cancellationToken: stoppingToken);
                    var archiveKeys = Builders<BroadcastSession>.IndexKeys;
                    await context.Collection<BroadcastSession>("sessions").Indexes.CreateManyAsync(
                    [
                        new(archiveKeys.Descending(value => value.StartedAtUtc).Descending(value => value.Id),
                            new CreateIndexOptions { Name = "live_archive_sessions" }),
                        new(archiveKeys.Ascending(value => value.RoomId).Descending(value => value.StartedAtUtc).Descending(value => value.Id),
                            new CreateIndexOptions { Name = "live_archive_room_sessions" }),
                        new(archiveKeys.Ascending(value => value.StreamerId).Descending(value => value.StartedAtUtc).Descending(value => value.Id),
                            new CreateIndexOptions { Name = "live_archive_streamer_sessions" })
                    ], cancellationToken: stoppingToken);
                    await context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).Indexes.CreateManyAsync(
                    [
                        new(Builders<OperationsAnalyticsJob>.IndexKeys.Ascending(value => value.State).Ascending(value => value.LeaseUntilUtc)
                            .Ascending(value => value.CreatedAtUtc), new CreateIndexOptions { Name = "operations_analytics_queue" }),
                        new(Builders<OperationsAnalyticsJob>.IndexKeys.Ascending(value => value.WorkerId).Ascending(value => value.State)
                            .Ascending(value => value.LeaseUntilUtc), new CreateIndexOptions { Name = "operations_analytics_worker_leases" }),
                        new(Builders<OperationsAnalyticsJob>.IndexKeys.Ascending(value => value.Kind).Ascending(value => value.State)
                            .Ascending(value => value.LastProgressAtUtc), new CreateIndexOptions { Name = "operations_analytics_report_preparation" }),
                        new(Builders<OperationsAnalyticsJob>.IndexKeys.Ascending(value => value.OwnerId).Ascending(value => value.Fingerprint),
                            new CreateIndexOptions { Name = "operations_analytics_owned_reports" }),
                        new(Builders<OperationsAnalyticsJob>.IndexKeys.Ascending(value => value.OwnerId).Ascending(value => value.Kind)
                            .Descending(value => value.CreatedAtUtc).Descending(value => value.Id),
                            new CreateIndexOptions { Name = "operations_analytics_report_history" })
                    ], cancellationToken: stoppingToken);
                    await context.Collection<OperationsAnalyticsPresetEntry>(OperationsAnalyticsPresetEntry.COLLECTION).Indexes.CreateOneAsync(
                        new CreateIndexModel<OperationsAnalyticsPresetEntry>(Builders<OperationsAnalyticsPresetEntry>.IndexKeys
                            .Ascending(value => value.OwnerId).Ascending(value => value.Name).Ascending(value => value.Id),
                            new CreateIndexOptions { Name = "operations_analytics_owned_presets" }), cancellationToken: stoppingToken);
                    await context.Collection<RecordingSegment>("segments").Indexes.CreateOneAsync(new CreateIndexModel<RecordingSegment>(Builders<RecordingSegment>.IndexKeys.Ascending(x => x.SessionId).Ascending(x => x.Revision).Ascending(x => x.StartOffsetMs)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingOwnership>("recordingOwnerships").Indexes.CreateOneAsync(new CreateIndexModel<RecordingOwnership>(
                        Builders<RecordingOwnership>.IndexKeys.Ascending(value => value.OwnerKind).Ascending(value => value.OwnerId).Ascending(value => value.State)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingAssignmentRecord>("recordingAssignments").Indexes.CreateOneAsync(new CreateIndexModel<RecordingAssignmentRecord>(
                        Builders<RecordingAssignmentRecord>.IndexKeys.Ascending(value => value.OwnerId).Ascending(value => value.State)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingSessionReceipt>("recordingSessions").Indexes.CreateOneAsync(new CreateIndexModel<RecordingSessionReceipt>(
                        Builders<RecordingSessionReceipt>.IndexKeys.Ascending(value => value.AssignmentId)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingCaptureBinding>("recordingCaptureBindings").Indexes.CreateOneAsync(new CreateIndexModel<RecordingCaptureBinding>(
                        Builders<RecordingCaptureBinding>.IndexKeys.Ascending(value => value.LogicalSessionId).Ascending(value => value.StartedAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingSessionTaskSnapshot>("recordingSessionTasks").Indexes.CreateOneAsync(new CreateIndexModel<RecordingSessionTaskSnapshot>(
                        Builders<RecordingSessionTaskSnapshot>.IndexKeys.Ascending(value => value.WorkerId).Descending(value => value.CreatedAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingUploadAbandonment>("recordingUploadAbandonments").Indexes.CreateManyAsync(
                    [
                        new(Builders<RecordingUploadAbandonment>.IndexKeys.Ascending(value => value.WorkerId).Ascending(value => value.AcknowledgedAtUtc)
                            .Ascending(value => value.CreatedAtUtc).Ascending(value => value.Id)),
                        new(Builders<RecordingUploadAbandonment>.IndexKeys.Ascending(value => value.AssignmentId))
                    ], cancellationToken: stoppingToken);
                    await context.Collection<TaskHistoryDismissal>("taskHistoryDismissals").Indexes.CreateOneAsync(new CreateIndexModel<TaskHistoryDismissal>(
                        Builders<TaskHistoryDismissal>.IndexKeys.Ascending(value => value.Scope).Ascending(value => value.ViewerId).Descending(value => value.CreatedAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<RecordingSegmentReceipt>("recordingSegments").Indexes.CreateOneAsync(new CreateIndexModel<RecordingSegmentReceipt>(
                        Builders<RecordingSegmentReceipt>.IndexKeys.Ascending(value => value.SessionId).Ascending(value => value.AssignmentId)), cancellationToken: stoppingToken);
                    await context.Collection<SessionBookmark>("sessionBookmarks").Indexes.CreateOneAsync(new CreateIndexModel<SessionBookmark>(
                        Builders<SessionBookmark>.IndexKeys.Ascending(x => x.SessionId).Ascending(x => x.OwnerId).Ascending(x => x.OffsetMs).Ascending(x => x.Id),
                        new CreateIndexOptions { Name = "session_bookmarks_session_owner_offset" }), cancellationToken: stoppingToken);
                    await context.Collection<MediaJob>("jobs").Indexes.CreateOneAsync(new CreateIndexModel<MediaJob>(Builders<MediaJob>.IndexKeys.Ascending(x => x.State).Ascending(x => x.CreatedAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<MediaJob>("jobs").Indexes.CreateOneAsync(new CreateIndexModel<MediaJob>(
                        Builders<MediaJob>.IndexKeys.Ascending(x => x.Kind).Ascending(x => x.State).Ascending(x => x.LeaseUntilUtc).Ascending(x => x.CreatedAtUtc),
                        new CreateIndexOptions { Name = "clipping_queue" }), cancellationToken: stoppingToken);
                    await context.Collection<MediaJob>("jobs").Indexes.CreateOneAsync(new CreateIndexModel<MediaJob>(
                        Builders<MediaJob>.IndexKeys.Ascending(x => x.RemoteWorkerId).Ascending(x => x.State).Ascending(x => x.LeaseUntilUtc),
                        new CreateIndexOptions { Name = "clipping_worker_jobs" }), cancellationToken: stoppingToken);
                    await context.Collection<MediaJob>("jobs").Indexes.CreateOneAsync(new CreateIndexModel<MediaJob>(Builders<MediaJob>.IndexKeys.Ascending(x => x.MutationKey), new CreateIndexOptions<MediaJob> { Unique = true, Name = "active_mutation", PartialFilterExpression = new BsonDocument("MutationKey", new BsonDocument("$type", "string")) }), cancellationToken: stoppingToken);
                    await context.Collection<Clip>("clips").Indexes.CreateOneAsync(new CreateIndexModel<Clip>(Builders<Clip>.IndexKeys.Ascending(x => x.OwnerId).Ascending(x => x.IsTrashed).Ascending(x => x.ExpiresAtUtc)), cancellationToken: stoppingToken);
                    await context.Collection<Clip>("clips").Indexes.CreateOneAsync(new CreateIndexModel<Clip>(
                        Builders<Clip>.IndexKeys.Ascending(x => x.IsTrashed).Descending(x => x.CreatedAtUtc).Descending(x => x.Id),
                        new CreateIndexOptions { Name = "clips_management_created" }), cancellationToken: stoppingToken);
                    await context.Collection<Clip>("clips").Indexes.CreateOneAsync(new CreateIndexModel<Clip>(
                        Builders<Clip>.IndexKeys.Ascending(x => x.OwnerId).Descending(x => x.CreatedAtUtc).Descending(x => x.Id),
                        new CreateIndexOptions<Clip> { Name = "clips_shared_owner_created",
                            PartialFilterExpression = Builders<Clip>.Filter.Type(x => x.ShareToken, BsonType.String) }),
                        cancellationToken: stoppingToken);
                    await context.Collection<TrashEntry>("trash").Indexes.CreateOneAsync(new CreateIndexModel<TrashEntry>(Builders<TrashEntry>.IndexKeys.Ascending(x => x.EntityId), new CreateIndexOptions { Unique = true, Name = "trash_entity_unique" }), cancellationToken: stoppingToken);
                    return;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning("Database index initialization will resume after recovery: {Message}", error.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}
