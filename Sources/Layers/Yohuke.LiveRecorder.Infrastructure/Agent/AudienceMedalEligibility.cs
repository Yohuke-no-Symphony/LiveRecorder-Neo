using System.Runtime.CompilerServices;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

/// <summary>从当前可见录像的已提交身份索引枚举互动观众。</summary>
public sealed class AudienceMedalEligibility(IMongoContext context)
{
    private readonly AgentIdentityIndex index = new(context);

    /// <summary>按 UID 去重，跨分页检查来源可见性和当前投影版本。</summary>
    public IAsyncEnumerable<string> EnumerateAsync(CancellationToken cancellationToken) =>
        EnumerateAsync(DateTime.UtcNow, cancellationToken);

    /// <summary>冻结候选 UID 的发现截止时间，供任务重启后继续准备同一范围。</summary>
    public async IAsyncEnumerable<string> EnumerateAsync(DateTime knownAtUtc, [EnumeratorCancellation] CancellationToken cancellationToken,
        bool requireCollection = false)
    {
        string? previousUid = null;
        await foreach (var row in ReadVisibleAsync(null, null, knownAtUtc, cancellationToken, requireCollection))
        {
            if (row.SubjectId != previousUid)
            {
                previousUid = row.SubjectId;
                yield return row.SubjectId;
            }
        }
    }

    /// <summary>检查观众当前是否仍有可见来源。</summary>
    public async Task<bool> ContainsAsync(string uid, CancellationToken cancellationToken) =>
        await SourceAsync(uid, cancellationToken) is not null;

    internal Task<string?> SourceAsync(string uid, CancellationToken cancellationToken) => SourceAsync(uid, null, cancellationToken);

    internal async Task<string?> SourceAsync(string uid, string? sessionId, CancellationToken cancellationToken,
        bool requireCollection = false)
    {
        await foreach (var row in ReadVisibleAsync(uid, sessionId, null, cancellationToken, requireCollection))
        {
            return row.SourceId;
        }
        return null;
    }

    private async IAsyncEnumerable<AgentIdentityRow> ReadVisibleAsync(string? uid, string? sessionId, DateTime? knownAtUtc,
        [EnumeratorCancellation] CancellationToken cancellationToken, bool requireCollection)
    {
        var filter = Builders<AgentIdentityRow>.Filter.Eq(row => row.Kind, "user");
        if (uid is not null)
        {
            filter &= Builders<AgentIdentityRow>.Filter.Eq(row => row.SubjectId, uid);
        }
        if (sessionId is not null)
        {
            filter &= Builders<AgentIdentityRow>.Filter.Eq(row => row.SourceId, sessionId);
        }
        if (knownAtUtc is { } cutoff)
        {
            filter &= Builders<AgentIdentityRow>.Filter.Exists(row => row.IndexedAtUtc, false) |
                Builders<AgentIdentityRow>.Filter.Lte(row => row.IndexedAtUtc, cutoff);
        }
        using var cursor = await index.Rows.Find(filter, new FindOptions { BatchSize = 256 })
            .SortBy(row => row.SubjectId).ThenByDescending(row => row.SeenAtUtc)
            .Project<AgentIdentityRow>(Builders<AgentIdentityRow>.Projection
                .Include(row => row.SubjectId).Include(row => row.Generation).Include(row => row.SourceId).Include(row => row.Kind))
            .ToCursorAsync(cancellationToken);
        while (await cursor.MoveNextAsync(cancellationToken))
        {
            foreach (var row in await index.VisibleUsersAsync(cursor.Current.ToArray(), cancellationToken, requireCollection))
            {
                yield return row;
            }
        }
    }
}
