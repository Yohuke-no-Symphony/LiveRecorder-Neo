using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    /// <summary>将快照加入自己的会话记录，重复加入会打开已创建的副本。</summary>
    public async Task<AgentConversation> JoinShareAsync(string recipient, string token, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var (share, _) = await OpenShareLinkAsync(recipient, token, joining: true, ct);
        var target = await Conversations.Find(c => c.OwnerId == recipient && c.JoinedShareId == share.Id && !c.Deleted).FirstOrDefaultAsync(ct);
        if (target is { Initializing: false })
        {
            return await OwnedAsync(target.Id, recipient, ct);
        }
        if (target is null)
        {
            target = new()
            {
                OwnerId = recipient, Title = share.Title, JoinedShareId = share.Id, Initializing = true,
                PresetId = (await ReadPreferencesAsync(recipient, ct)).LastPresetId,
                RawArchiveSessionIds = share.RawArchiveSessionIds, SourceSessionIds = share.SourceSessionIds, RequiredPermissions = share.RequiredPermissions
            };
            await Conversations.InsertOneAsync(target, cancellationToken: ct);
        }
        var targetId = target.Id;
        try
        {
            using var cursor = await SharedTurns.Find(t => t.ShareId == share.Id && t.Revision == share.Revision).ToCursorAsync(ct);
            while (await cursor.MoveNextAsync(ct))
            {
                foreach (var row in cursor.Current)
                {
                    var turn = new AgentTurn
                    {
                        Id = targetId + "-" + row.Id, OwnerId = recipient, ConversationId = targetId, CreatedAtUtc = row.CreatedAtUtc,
                        Question = row.Question, ModelQuestion = row.Question, Draft = row.Draft, Guidance = row.Guidance,
                        ScopeTracked = true, RawArchiveSessionIds = share.RawArchiveSessionIds, RequiredPermissions = share.RequiredPermissions, SourceSessionIds = share.SourceSessionIds,
                        GuidanceActivityCounts = row.GuidanceActivityCounts, GuidanceMentions = row.GuidanceMentions, GuidanceOffsets = row.GuidanceOffsets, Mentions = row.Mentions, Model = row.Model, State = row.State, SharedCopy = true,
                        Activities = row.Activities.Select((a, i) => new AgentActivity
                        {
                            Id = row.Id + "-" + i, Name = a.Name, State = a.State, DraftOffset = a.DraftOffset, UserInput = a.UserInput
                        }).ToList()
                    };
                    await Turns.ReplaceOneAsync(t => t.Id == turn.Id, turn, new ReplaceOptions { IsUpsert = true }, ct);
                    var files = await Artifacts.Find(a => a.ConversationId == share.ConversationId && a.OwnerId == share.OwnerId &&
                        row.ArtifactIds.Contains(a.Id)).ToListAsync(ct);
                    foreach (var file in files)
                    {
                        var origin = BlobPath(share.OwnerId, file.Sha256);
                        var destination = BlobPath(recipient, file.Sha256);
                        file.Id = Hash(targetId + ":" + file.Id);
                        file.OwnerId = recipient;
                        file.ConversationId = targetId;
                        file.TurnId = turn.Id;
                        file.Imported = true;
                        await Artifacts.ReplaceOneAsync(a => a.Id == file.Id, file, new ReplaceOptions { IsUpsert = true }, ct);
                        if (!File.Exists(destination))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                            var staging = destination + "." + Guid.NewGuid().ToString("N") + ".part";
                            try
                            {
                                File.Copy(origin, staging);
                                File.Move(staging, destination);
                            }
                            finally
                            {
                                File.Delete(staging);
                            }
                        }
                    }
                }
            }
            await CheckShareAccessAsync(share, recipient, joining: true, ct);
            target.Initializing = false;
            await Conversations.UpdateOneAsync(c => c.Id == targetId, Builders<AgentConversation>.Update.Set(c => c.Initializing, false), cancellationToken: ct);
            return target;
        }
        catch
        {
            var failed = await Conversations.UpdateOneAsync(c => c.Id == targetId && c.Initializing,
                Builders<AgentConversation>.Update.Set(c => c.Deleted, true), cancellationToken: CancellationToken.None);
            if (failed.MatchedCount > 0)
            {
                await PurgeAsync(target, CancellationToken.None);
                await Conversations.DeleteOneAsync(c => c.Id == targetId && c.Initializing && c.Deleted, CancellationToken.None);
            }
            throw;
        }
    }

    /// <summary>向持有本会话租约的 Worker 提供复制到本账号的已分享文件。</summary>
    public async Task<(AgentArtifact Metadata, Stream Content)> OpenImportAsync(string worker, string turnId, int attempt, string token, string artifactId, CancellationToken ct)
    {
        var (turn, chat) = await LeaseAsync(worker, turnId, attempt, token, ct);
        if (turn.Kind != "chat" || turn.State != "Running" || !await Artifacts.Find(a => a.Id == artifactId && a.Imported && a.ConversationId == chat.Id).AnyAsync(ct))
        {
            throw Missing();
        }
        return await OpenAsync(chat.OwnerId, chat.Id, artifactId, ct);
    }
}
