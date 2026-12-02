using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    private IMongoCollection<AgentConversationShare> Shares => db.Collection<AgentConversationShare>("agent_shares");
    private IMongoCollection<AgentSharedTurn> SharedTurns => db.Collection<AgentSharedTurn>("agent_shared_turns");
    private IMongoCollection<UserAccount> Accounts => db.Collection<UserAccount>("users");

    /// <summary>通过站内显示名、账号 ID 或完整邮箱搜索可接收分享的账号。</summary>
    public async Task<object> RecipientsAsync(string owner, string? query, CancellationToken ct)
    {
        var term = query?.Trim() ?? "";
        if (term.Length > 100)
        {
            throw Invalid();
        }
        var users = Builders<UserAccount>.Filter;
        var filter = users.Where(u => u.Id != owner && u.Status == "Active") &
            (users.Eq(u => u.Role, "Admin") | users.AnyEq<string>("Permissions", PermissionIds.AGENT_USE));
        if (term.Length > 0)
        {
            filter &= users.Regex(u => u.DisplayName, new BsonRegularExpression(Regex.Escape(term), "i")) |
                users.Eq(u => u.NormalizedEmail, term.ToLowerInvariant()) | users.Eq(u => u.Id, term);
        }
        return await Accounts.Find(filter).SortBy(u => u.DisplayName).ThenBy(u => u.Id).Limit(30)
            .Project(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
    }

    /// <summary>列出所有者已授权的接收者。</summary>
    public async Task<object> ManagedSharesAsync(string owner, string id, CancellationToken ct)
    {
        await OwnedAsync(id, owner, ct);
        var rows = await Shares.Find(s => s.OwnerId == owner && s.ConversationId == id).SortByDescending(s => s.PublishedAtUtc).ToListAsync(ct);
        var ids = rows.Select(s => s.RecipientId).Distinct().ToArray();
        var accounts = await Accounts.Find(u => ids.Contains(u.Id)).Project(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
        var names = accounts.ToDictionary(u => u.Id, u => u.DisplayName);
        return rows.Select(s => new { s.RecipientId, displayName = names.GetValueOrDefault(s.RecipientId, s.RecipientId), s.ThroughTurnId, s.PublishedAtUtc });
    }

    /// <summary>冻结截至指定回合的消息和附件清单，全部写入后一次切换接收者可见版本。</summary>
    public async Task PublishShareAsync(string owner, string id, string recipient, string throughTurn, CancellationToken ct)
    {
        if (recipient == owner)
        {
            throw Invalid();
        }
        await using var guard = await LockAsync(ct);
        var chat = await OwnedAsync(id, owner, ct);
        var cutoff = await Turns.Find(t => t.Id == throughTurn && t.ConversationId == id && t.Kind == "chat")
            .FirstOrDefaultAsync(ct) ?? throw Missing();
        await data.RecheckSourcesAsync(recipient, [PermissionIds.AGENT_USE], [], ct);
        var permissions = new HashSet<string> { PermissionIds.AGENT_USE };
        var sessionIds = new HashSet<string>();
        var share = new AgentConversationShare
        {
            Id = Hash(id + ":share:" + recipient), ConversationId = id, OwnerId = owner, RecipientId = recipient,
            ThroughTurnId = throughTurn, Revision = Guid.NewGuid().ToString("N"), PublishedAtUtc = DateTime.UtcNow,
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
                }
                var turnIds = page.Select(t => t.Id).ToArray();
                var artifacts = await Artifacts.Find(a => a.ConversationId == id && turnIds.Contains(a.TurnId))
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
                PermissionIds.VIEW_ANALYTICS or PermissionIds.VIEW_OPERATIONS_ANALYTICS).ToArray();
            share.SourceSessionIds = sessionIds.ToArray();
            await data.RecheckSourcesAsync(recipient, share.RequiredPermissions, share.SourceSessionIds, ct);
            await Shares.ReplaceOneAsync(s => s.Id == share.Id, share, new ReplaceOptions { IsUpsert = true }, ct);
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
    }

    /// <summary>撤销指定接收者并清除这次分享的所有快照。</summary>
    public async Task RevokeShareAsync(string owner, string id, string recipient, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        if (!await Conversations.Find(c => c.Id == id && c.OwnerId == owner).AnyAsync(ct))
        {
            throw Missing();
        }
        var key = Hash(id + ":share:" + recipient);
        await Shares.DeleteOneAsync(s => s.Id == key, ct);
        await SharedTurns.DeleteManyAsync(t => t.ShareId == key, ct);
    }

    private async Task CheckShareAsync(AgentConversationShare share, string recipient, CancellationToken ct)
    {
        if (!await Conversations.Find(c => c.Id == share.ConversationId && c.OwnerId == share.OwnerId && !c.Deleted).AnyAsync(ct))
        {
            throw Missing();
        }
        await data.RecheckSourcesAsync(recipient, share.RequiredPermissions, share.SourceSessionIds, ct);
        await data.RecheckSourcesAsync(share.OwnerId, share.RequiredPermissions, share.SourceSessionIds, ct);
    }

    private async Task<AgentConversationShare> ReceivedAsync(string recipient, string id, CancellationToken ct)
    {
        var share = await Shares.Find(s => s.Id == id && s.RecipientId == recipient).FirstOrDefaultAsync(ct) ?? throw Missing();
        await CheckShareAsync(share, recipient, ct);
        return share;
    }

    /// <summary>分页列出仍可读取的定向分享。</summary>
    public async Task<object> ReceivedSharesAsync(string recipient, string? before, CancellationToken ct)
    {
        var filter = Builders<AgentConversationShare>.Filter.Eq(s => s.RecipientId, recipient);
        if (before is not null)
        {
            var anchor = await Shares.Find(filter & Builders<AgentConversationShare>.Filter.Eq(s => s.Id, before)).FirstOrDefaultAsync(ct) ?? throw Missing();
            filter &= Builders<AgentConversationShare>.Filter.Lt(s => s.PublishedAtUtc, anchor.PublishedAtUtc) |
                Builders<AgentConversationShare>.Filter.Eq(s => s.PublishedAtUtc, anchor.PublishedAtUtc) & Builders<AgentConversationShare>.Filter.Lt(s => s.Id, before);
        }
        var rows = await Shares.Find(filter).SortByDescending(s => s.PublishedAtUtc).ThenByDescending(s => s.Id).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var items = new List<object>();
        foreach (var share in rows.Take(PAGE_SIZE))
        {
            try
            {
                await CheckShareAsync(share, recipient, ct);
                items.Add(new { share.Id, share.Title, share.PublishedAtUtc });
            }
            catch (InfrastructureException ex) when (ex.StatusCode is 401 or 403 or 404)
            {
                continue;
            }
        }
        return new { items, nextBefore = rows.Count > PAGE_SIZE ? rows[PAGE_SIZE - 1].Id : null };
    }

    /// <summary>读取所发布版本的一页，仅返回展示字段。</summary>
    public async Task<object> SharedPageAsync(string recipient, string id, string? before, CancellationToken ct)
    {
        var share = await ReceivedAsync(recipient, id, ct);
        var filter = Builders<AgentSharedTurn>.Filter.Where(t => t.ShareId == id && t.Revision == share.Revision);
        if (before is not null)
        {
            var anchor = await SharedTurns.Find(filter & Builders<AgentSharedTurn>.Filter.Eq(t => t.Id, before)).FirstOrDefaultAsync(ct) ?? throw Missing();
            filter &= Builders<AgentSharedTurn>.Filter.Lt(t => t.CreatedAtUtc, anchor.CreatedAtUtc) |
                Builders<AgentSharedTurn>.Filter.Eq(t => t.CreatedAtUtc, anchor.CreatedAtUtc) & Builders<AgentSharedTurn>.Filter.Lt(t => t.Id, before);
        }
        var rows = await SharedTurns.Find(filter).SortByDescending(t => t.CreatedAtUtc).ThenByDescending(t => t.Id).Limit(PAGE_SIZE + 1).ToListAsync(ct);
        var page = rows.Take(PAGE_SIZE).Reverse().ToArray();
        var ids = page.SelectMany(t => t.ArtifactIds).Distinct().ToArray();
        var files = await Artifacts.Find(a => a.ConversationId == share.ConversationId && ids.Contains(a.Id))
            .Project(a => new { a.Id, a.Name, a.ContentType, a.Size }).ToListAsync(ct);
        if (!await Shares.Find(s => s.Id == share.Id && s.Revision == share.Revision).AnyAsync(ct))
        {
            throw Missing();
        }
        return new { share.Id, share.Revision, share.Title, share.PublishedAtUtc, turns = page, files, nextBefore = rows.Count > PAGE_SIZE ? page[0].Id : null };
    }

    /// <summary>核验实时授权并打开该快照清单中的附件。</summary>
    public async Task<(AgentArtifact Metadata, Stream Content)> OpenSharedAsync(string recipient, string id, string artifactId, CancellationToken ct)
    {
        var share = await ReceivedAsync(recipient, id, ct);
        if (!await SharedTurns.Find(t => t.ShareId == id && t.Revision == share.Revision && t.ArtifactIds.Contains(artifactId)).AnyAsync(ct))
        {
            throw Missing();
        }
        var file = await Artifacts.Find(a => a.Id == artifactId && a.ConversationId == share.ConversationId &&
            a.OwnerId == share.OwnerId).FirstOrDefaultAsync(ct) ?? throw Missing();
        return (file, File.OpenRead(BlobPath(share.OwnerId, file.Sha256)));
    }
}
