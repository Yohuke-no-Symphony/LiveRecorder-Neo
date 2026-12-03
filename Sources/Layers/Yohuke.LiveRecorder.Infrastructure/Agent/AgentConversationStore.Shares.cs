using System.Buffers.Text;
using System.Security.Cryptography;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    private IMongoCollection<AgentConversationShare> Shares => db.Collection<AgentConversationShare>("agent_shares");
    private IMongoCollection<AgentSharedTurn> SharedTurns => db.Collection<AgentSharedTurn>("agent_shared_turns");

    private static object ShareLinkView(AgentConversationShare share) => new
    {
        share.Id, share.Token, share.ThroughTurnId, share.ThroughQuestion, share.PublishedAtUtc, share.AllowUnprivilegedView
    };

    /// <summary>列出当前会话所有仍可访问的分享链接。</summary>
    public async Task<object> ShareLinksAsync(string owner, string id, CancellationToken ct)
    {
        await OwnedAsync(id, owner, ct);
        var links = await Shares.Find(s => s.ConversationId == id && s.OwnerId == owner && s.Token != null)
            .SortByDescending(s => s.PublishedAtUtc).ThenByDescending(s => s.Id).ToListAsync(ct);
        return links.Select(ShareLinkView);
    }

    /// <summary>冻结截至指定回合的消息和附件，并为本次发布生成独立链接。</summary>
    public async Task<object> PublishShareLinkAsync(string owner, string id, string throughTurn, bool allowUnprivilegedView,
        string clientId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(throughTurn) || throughTurn.Length > 256 || string.IsNullOrWhiteSpace(clientId) || clientId.Length > 256)
        {
            throw Invalid();
        }
        await using var guard = await LockAsync(ct);
        var chat = await OwnedAsync(id, owner, ct);
        var shareId = Hash(id + ":share-link:" + clientId);
        var previous = await Shares.Find(s => s.Id == shareId).FirstOrDefaultAsync(ct);
        if (previous is not null)
        {
            if (previous.Token is null || previous.ThroughTurnId != throughTurn || previous.AllowUnprivilegedView != allowUnprivilegedView)
            {
                throw Conflict();
            }
            return ShareLinkView(previous);
        }
        var cutoff = await Turns.Find(t => t.Id == throughTurn && t.ConversationId == id && t.Kind == "chat")
            .FirstOrDefaultAsync(ct) ?? throw Missing();
        var permissions = new HashSet<string> { PermissionIds.AGENT_USE };
        var sessionIds = new HashSet<string>();
        var rawArchiveIds = new HashSet<string>();
        var share = new AgentConversationShare
        {
            Id = shareId,
            ConversationId = id,
            OwnerId = owner,
            Token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            AllowUnprivilegedView = allowUnprivilegedView,
            ThroughTurnId = throughTurn,
            ThroughQuestion = cutoff.Question,
            Revision = Guid.NewGuid().ToString("N"),
            PublishedAtUtc = DateTime.UtcNow,
            Title = chat.Title
        };
        try
        {
            var f = Builders<AgentTurn>.Filter;
            var prefix = f.Lt(t => t.CreatedAtUtc, cutoff.CreatedAtUtc) |
                f.Eq(t => t.CreatedAtUtc, cutoff.CreatedAtUtc) & f.Lte(t => t.Id, cutoff.Id);
            using var cursor = await Turns.Find(f.Where(t => t.ConversationId == id && t.Kind == "chat") & prefix)
                .SortBy(t => t.CreatedAtUtc).ThenBy(t => t.Id).ToCursorAsync(ct);
            var ordinal = 0L;
            while (await cursor.MoveNextAsync(ct))
            {
                var page = cursor.Current.ToArray();
                if (page.Any(t => ActiveStates.Contains(t.State)))
                {
                    throw Conflict();
                }
                if (page.Length == 0)
                {
                    continue;
                }
                foreach (var turn in page)
                {
                    permissions.UnionWith(turn.ScopeTracked ? turn.RequiredPermissions : chat.RequiredPermissions);
                    sessionIds.UnionWith(turn.ScopeTracked ? turn.SourceSessionIds : chat.SourceSessionIds);
                    rawArchiveIds.UnionWith(turn.ScopeTracked
                        ? AgentDataTools.ArchiveDependencies(turn.RawArchiveSessionIds, turn.RequiredPermissions, turn.SourceSessionIds)
                        : AgentDataTools.ArchiveDependencies(chat.RawArchiveSessionIds, chat.RequiredPermissions, chat.SourceSessionIds));
                }
                var turnIds = page.Select(t => t.Id).ToArray();
                var artifacts = await Artifacts.Find(a => a.OwnerId == owner && a.ConversationId == id && turnIds.Contains(a.TurnId))
                    .Project(a => new { a.Id, a.TurnId }).ToListAsync(ct);
                var byTurn = artifacts.ToLookup(a => a.TurnId, a => a.Id);
                var rows = new List<AgentSharedTurn>(page.Length);
                foreach (var turn in page)
                {
                    var rowId = FormattableString.Invariant($"{share.Revision}-{ordinal++:D12}");
                    rows.Add(AgentShareTranscript.Capture(turn, rowId, share, byTurn[turn.Id]));
                }
                await SharedTurns.InsertManyAsync(rows, cancellationToken: ct);
            }
            share.RequiredPermissions = permissions.Where(p => p is PermissionIds.AGENT_USE or PermissionIds.VIEW_RECORDINGS or
                PermissionIds.VIEW_LIVE_ARCHIVES or PermissionIds.VIEW_ANALYTICS or PermissionIds.VIEW_OPERATIONS_ANALYTICS).ToArray();
            share.SourceSessionIds = sessionIds.ToArray();
            share.RawArchiveSessionIds = rawArchiveIds.ToArray();
            await data.RecheckSourcesAsync(owner, share.RequiredPermissions, share.SourceSessionIds, ct, share.RawArchiveSessionIds);
            await Shares.InsertOneAsync(share, cancellationToken: ct);
        }
        catch
        {
            if (!await Shares.Find(s => s.Id == share.Id && s.Revision == share.Revision).AnyAsync(CancellationToken.None))
            {
                await SharedTurns.DeleteManyAsync(t => t.ShareId == share.Id && t.Revision == share.Revision, CancellationToken.None);
            }
            throw;
        }
        await SharedTurns.DeleteManyAsync(t => t.ShareId == share.Id && t.Revision != share.Revision, ct);
        return ShareLinkView(share);
    }

    /// <summary>撤销链接后保留发布请求标识，清除对应的快照回合。</summary>
    public async Task RevokeShareLinkAsync(string owner, string id, string shareId, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var result = await Shares.UpdateOneAsync(s => s.Id == shareId && s.OwnerId == owner && s.ConversationId == id,
            Builders<AgentConversationShare>.Update.Unset(s => s.Token), cancellationToken: ct);
        if (result.MatchedCount == 0)
        {
            throw Missing();
        }
        await SharedTurns.DeleteManyAsync(t => t.ShareId == shareId, ct);
    }

    private async Task<bool> CheckShareAccessAsync(AgentConversationShare share, string viewer, bool joining, CancellationToken ct)
    {
        if (!await Conversations.Find(c => c.Id == share.ConversationId && c.OwnerId == share.OwnerId && !c.Deleted).AnyAsync(ct))
        {
            throw Missing();
        }
        await data.RecheckSourcesAsync(share.OwnerId, share.RequiredPermissions, share.SourceSessionIds, ct, share.RawArchiveSessionIds);
        var canJoin = await data.CanUseAgentAsync(viewer, share.RequiredPermissions, ct);
        if (!canJoin && (joining || !share.AllowUnprivilegedView))
        {
            throw new InfrastructureException(MessageCode.REQUEST_FORBIDDEN, 403);
        }
        return canJoin;
    }

    private async Task<(AgentConversationShare Share, bool CanJoin)> OpenShareLinkAsync(string viewer, string token,
        bool joining, CancellationToken ct)
    {
        var share = await Shares.Find(s => s.Token != null && s.Token == token).FirstOrDefaultAsync(ct) ?? throw Missing();
        return (share, await CheckShareAccessAsync(share, viewer, joining, ct));
    }

    /// <summary>读取所发布版本的一页，仅返回展示字段。</summary>
    public async Task<object> SharedPageAsync(string viewer, string token, string? before, CancellationToken ct)
    {
        var (share, canJoin) = await OpenShareLinkAsync(viewer, token, joining: false, ct);
        var filter = Builders<AgentSharedTurn>.Filter.Where(t => t.ShareId == share.Id && t.Revision == share.Revision);
        if (before is not null)
        {
            var anchor = await SharedTurns.Find(filter & Builders<AgentSharedTurn>.Filter.Eq(t => t.Id, before)).FirstOrDefaultAsync(ct) ?? throw Missing();
            filter &= Builders<AgentSharedTurn>.Filter.Lt(t => t.CreatedAtUtc, anchor.CreatedAtUtc) |
                Builders<AgentSharedTurn>.Filter.Eq(t => t.CreatedAtUtc, anchor.CreatedAtUtc) & Builders<AgentSharedTurn>.Filter.Lt(t => t.Id, before);
        }
        var rows = await SharedTurns.Find(filter).SortByDescending(t => t.CreatedAtUtc).ThenByDescending(t => t.Id).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var page = rows.Take(PAGE_SIZE).Reverse().ToArray();
        var ids = page.SelectMany(t => t.ArtifactIds).Distinct().ToArray();
        var files = await Artifacts.Find(a => a.OwnerId == share.OwnerId && a.ConversationId == share.ConversationId && ids.Contains(a.Id))
            .Project(a => new { a.Id, a.Name, a.ContentType, a.Size }).ToListAsync(ct);
        if (!await Shares.Find(s => s.Id == share.Id && s.Token == token).AnyAsync(ct))
        {
            throw Missing();
        }
        return new { share.Id, share.Revision, share.Title, share.PublishedAtUtc, canJoin, turns = page, files,
            nextBefore = rows.Count > PAGE_SIZE ? page[0].Id : null };
    }

    /// <summary>核验实时授权并打开该快照清单中的附件。</summary>
    public async Task<(AgentArtifact Metadata, Stream Content)> OpenSharedAsync(string viewer, string token, string artifactId, CancellationToken ct)
    {
        var (share, _) = await OpenShareLinkAsync(viewer, token, joining: false, ct);
        if (!await SharedTurns.Find(t => t.ShareId == share.Id && t.Revision == share.Revision && t.ArtifactIds.Contains(artifactId)).AnyAsync(ct))
        {
            throw Missing();
        }
        var file = await Artifacts.Find(a => a.Id == artifactId && a.ConversationId == share.ConversationId &&
            a.OwnerId == share.OwnerId).FirstOrDefaultAsync(ct) ?? throw Missing();
        return (file, File.OpenRead(BlobPath(share.OwnerId, file.Sha256)));
    }
}
