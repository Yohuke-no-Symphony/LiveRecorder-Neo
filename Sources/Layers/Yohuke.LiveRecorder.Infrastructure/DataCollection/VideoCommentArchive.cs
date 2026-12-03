using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

/// <summary>保存投稿评论变化，并按当时可见的版本读取作者和原文。</summary>
public sealed partial class VideoCommentArchive(IMongoContext context)
{
    private const int PAGE_SIZE = 30;
    private static readonly FilterDefinitionBuilder<VideoCommentVersion> Filter = Builders<VideoCommentVersion>.Filter;
    private IMongoCollection<VideoCommentVersion> Versions => context.Collection<VideoCommentVersion>(VideoCommentVersion.COLLECTION);

    private IMongoCollection<VideoCommentAuthorAlias> Authors => context.Collection<VideoCommentAuthorAlias>(VideoCommentAuthorAlias.COLLECTION);

    /// <summary>按页保存变化的评论。相同租约页的重复提交使用相同文档键。</summary>
    public async Task WritePageAsync(PlatformCollectionJob job, PlatformCommentPage page, DateTime observedAtUtc,
        CancellationToken ct, DateTime? receivedAtUtc = null)
    {
        if (page.Items.Length == 0)
        {
            return;
        }
        var bvid = job.Bvid ?? throw Invalid();
        var items = page.Items.DistinctBy(item => item.Rpid).ToArray();
        var scope = Scope(job.StreamerId, bvid) & RealComments & Filter.In(row => row.Comment.Rpid, items.Select(item => item.Rpid));
        var previous = (await Latest(scope & Filter.Lte(row => row.Comment.ObservedAtUtc, observedAtUtc)).ToListAsync(ct))
            .ToDictionary(item => item.Rpid);
        var receivedAt = receivedAtUtc ?? DateTime.UtcNow;
        var writes = new List<WriteModel<VideoCommentVersion>>();
        foreach (var item in items)
        {
            previous.TryGetValue(item.Rpid, out var prior);
            var emoticons = item.Emoticons?.OrderBy(emoticon => emoticon.Text, StringComparer.Ordinal).ToArray();
            if (emoticons is null && prior is not null && prior.Text == item.Text)
            {
                emoticons = prior.Emoticons;
            }
            var comment = new ArchivedVideoComment(job.StreamerId, bvid, job.VideoTitle ?? bvid, item.Rpid,
                item.RootRpid, item.ParentRpid, item.Uid, item.Name, item.Text, item.PublishedAtUtc, observedAtUtc,
                item.Likes, item.ReplyCount, emoticons);
            if (prior is not null && SameVersion(prior, comment))
            {
                continue;
            }
            var id = $"{job.Id}:{page.Page}:{item.Rpid}";
            writes.Add(new UpdateOneModel<VideoCommentVersion>(Filter.Eq(row => row.Id, id),
                Builders<VideoCommentVersion>.Update.SetOnInsert(row => row.Comment, comment)
                    .SetOnInsert(row => row.CreatedAtUtc, receivedAt)) { IsUpsert = true });
        }
        if (writes.Count > 0)
        {
            await Versions.BulkWriteAsync(writes, cancellationToken: ct);
        }
        await IndexPageAuthorsAsync(job.StreamerId, scope, ct);
    }

    internal async Task<Dictionary<string, DateTime>> ReadRootArchiveStartsAsync(string streamerId, IEnumerable<string> bvids,
        CancellationToken ct)
    {
        var scope = Filter.Eq(row => row.Comment.StreamerId, streamerId) & Filter.Eq(row => row.Comment.RootRpid, null) & RealComments &
                    Filter.In(row => row.Comment.Bvid, bvids);
        var roots = await Versions.Aggregate().Match(scope)
            .SortBy(row => row.Comment.Bvid).ThenBy(row => row.CreatedAtUtc)
            .Group(row => row.Comment.Bvid, group => new { Bvid = group.Key, FirstReceivedAtUtc = group.First().CreatedAtUtc })
            .ToListAsync(ct);
        return roots.ToDictionary(row => row.Bvid, row => row.FirstReceivedAtUtc, StringComparer.Ordinal);
    }

    private static bool SameVersion(ArchivedVideoComment prior, ArchivedVideoComment comment) =>
        (prior with { ObservedAtUtc = comment.ObservedAtUtc, Emoticons = comment.Emoticons }) == comment &&
        (prior.Emoticons ?? []).SequenceEqual(comment.Emoticons ?? []);

    private async Task IndexPageAuthorsAsync(string streamerId, FilterDefinition<VideoCommentVersion> page, CancellationToken ct)
    {
        using var aliases = await Versions.Aggregate(new AggregateOptions { AllowDiskUse = true, BatchSize = 256 }).Match(page & RealComments)
            .Group(row => new { row.Comment.Uid, row.Comment.Name }, group => new
            {
                group.Key.Uid, group.Key.Name,
                FirstVisible = group.Min(row => row.CreatedAtUtc >= row.Comment.ObservedAtUtc ? row.CreatedAtUtc : row.Comment.ObservedAtUtc)
            }).ToCursorAsync(ct);
        while (await aliases.MoveNextAsync(ct))
        {
            var writes = new List<WriteModel<VideoCommentAuthorAlias>>();
            foreach (var alias in aliases.Current)
            {
                var id = $"{alias.Uid}:{streamerId.Length}:{streamerId}:{alias.Name}";
                var normalized = alias.Name.ToUpperInvariant();
                var update = Builders<VideoCommentAuthorAlias>.Update.SetOnInsert(row => row.StreamerId, streamerId)
                    .SetOnInsert(row => row.Uid, alias.Uid).SetOnInsert(row => row.Name, alias.Name)
                    .SetOnInsert(row => row.NormalizedName, normalized)
                    .SetOnInsert(row => row.Terms, IdentitySearchTerms.Create(normalized, alias.Uid))
                    .Min(row => row.FirstVisibleAtUtc, alias.FirstVisible);
                writes.Add(new UpdateOneModel<VideoCommentAuthorAlias>(Builders<VideoCommentAuthorAlias>.Filter.Eq(row => row.Id, id), update)
                {
                    IsUpsert = true
                });
            }
            if (writes.Count > 0)
            {
                await Authors.BulkWriteAsync(writes, new BulkWriteOptions { IsOrdered = false }, ct);
            }
        }
    }

    /// <summary>按主播、视频、作者或平台评论 ID 检索指定归档时点的原文。</summary>
    public Task<PlatformArchivePage<ArchivedVideoComment>> ReadAsync(string? streamerId, string? bvid, string? uid,
        string? rpid, DateTime asOfUtc, int page, CancellationToken ct, DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        if (new[] { streamerId, bvid, uid, rpid }.All(string.IsNullOrWhiteSpace) || fromUtc >= toUtc)
        {
            throw Invalid();
        }
        var scope = Scope(streamerId, bvid) & Visible(asOfUtc) & RealComments;
        if (uid is not null)
        {
            scope &= Filter.Eq(row => row.Comment.Uid, uid);
        }
        if (rpid is not null)
        {
            scope &= Filter.Eq(row => row.Comment.Rpid, rpid);
        }
        if (fromUtc is { } from)
        {
            scope &= Filter.Gte(row => row.Comment.PublishedAtUtc, from);
        }
        if (toUtc is { } to)
        {
            scope &= Filter.Lt(row => row.Comment.PublishedAtUtc, to);
        }
        return CommentsPageAsync(scope, page, ct);
    }

    /// <summary>按匹配的观测昵称或 UID 搜索，合并同一 UID 的多条发言。</summary>
    public Task<PlatformArchivePage<VideoCommentAuthor>> SearchAuthorsAsync(string? uid, string? query, string? streamerId,
        DateTime asOfUtc, int page, CancellationToken ct)
    {
        var filters = Builders<VideoCommentAuthorAlias>.Filter;
        var scope = filters.Lte(row => row.FirstVisibleAtUtc, asOfUtc);
        if (streamerId is not null)
        {
            scope &= filters.Eq(row => row.StreamerId, streamerId);
        }
        if (uid is not null)
        {
            scope &= filters.Eq(row => row.Uid, uid);
        }
        var term = query?.Trim().ToUpperInvariant() ?? "";
        if (term.Length > 0)
        {
            var literal = new BsonRegularExpression(Regex.Escape(term).Replace("\0", "\\x00"));
            scope &= filters.AnyEq(row => row.Terms, IdentitySearchTerms.SubstringKey(term)) &
                (filters.Regex(row => row.NormalizedName, literal) | filters.Regex(row => row.Uid, literal));
        }
        var matches = Authors.Aggregate(new AggregateOptions { AllowDiskUse = true }).Match(scope)
            .Project(row => new { row.Uid, row.Name, row.NormalizedName, row.FirstVisibleAtUtc, ExactName = row.NormalizedName == term })
            .SortByDescending(row => row.ExactName).ThenByDescending(row => row.FirstVisibleAtUtc).ThenBy(row => row.Name)
            .AppendStage<BsonDocument>(new BsonDocument("$group", new BsonDocument
            {
                { "_id", "$Uid" }, { "Name", new BsonDocument("$first", "$Name") },
                { "normalized", new BsonDocument("$first", "$NormalizedName") }
            }))
            .AppendStage<BsonDocument>(new BsonDocument("$set", new BsonDocument("exact",
                new BsonDocument("$in", new BsonArray { new BsonDocument("$literal", term), new BsonArray { "$_id", "$normalized" } }))))
            .Sort(new BsonDocument { { "exact", -1 }, { "Name", 1 }, { "_id", 1 } })
            .AppendStage<VideoCommentAuthor>(new BsonDocument("$project", new BsonDocument { { "_id", 0 }, { "Uid", "$_id" }, { "Name", 1 } }));
        return PageAsync(matches, page, ct);
    }

    /// <summary>验证指定时点之前确实观测过该 UID 与昵称的组合。</summary>
    public Task<bool> HasAuthorAsync(string uid, string name, DateTime asOfUtc, CancellationToken ct) =>
        Authors.Find(row => row.Uid == uid && row.Name == name && row.FirstVisibleAtUtc <= asOfUtc).AnyAsync(ct);

    /// <summary>分页读取视频主评论或某个根楼的回复，并报告独立的归档条数。</summary>
    public async Task<ArchiveVideoCommentPage> ThreadAsync(string streamerId, string bvid, string? rootRpid, int page,
        DateTime asOfUtc, CancellationToken ct)
    {
        if (bvid.Length != 12 || !bvid.StartsWith("BV", StringComparison.Ordinal) || !bvid.All(char.IsAsciiLetterOrDigit) ||
            rootRpid is not null && (rootRpid.Length is 0 or > 32 || !rootRpid.All(char.IsAsciiDigit)))
        {
            throw Invalid();
        }
        var scope = Scope(streamerId, bvid) & Visible(asOfUtc);
        var records = await CommentsPageAsync(scope & Filter.Eq(row => row.Comment.RootRpid, rootRpid), page, ct);
        var distinct = Versions.Aggregate().Match(scope & RealComments)
            .Group(row => row.Comment.Rpid, group => new { Rpid = group.Key });
        var count = (await distinct.Count().FirstOrDefaultAsync(ct))?.Count ?? 0;
        var coverage = await CoverageAsync(streamerId, bvid, count, ct);
        var replies = new Dictionary<string, long>();
        if (rootRpid is null && records.Items.Count > 0)
        {
            var roots = records.Items.Select(item => item.Rpid);
            var grouped = await Latest(scope & Filter.In(row => row.Comment.RootRpid, roots))
                .Group(item => item.RootRpid, group => new { Root = group.Key, Count = group.LongCount() })
                .ToListAsync(ct);
            replies = grouped.ToDictionary(item => item.Root!, item => item.Count);
        }
        return new(records.Items, page, records.PageSize, records.Total, records.NextPage, count, coverage, replies);
    }

    private async Task<string> CoverageAsync(string streamerId, string bvid, long count, CancellationToken ct)
    {
        var jobs = context.Collection<PlatformCollectionJob>(PlatformCollectionJob.COLLECTION);
        var batch = await jobs.Find(Builders<PlatformCollectionJob>.Filter.Ne(job => job.ArchiveDataPurged, true) &
            Builders<PlatformCollectionJob>.Filter.Where(job => job.StreamerId == streamerId && job.Bvid == bvid &&
                job.Kind == PlatformCollectionAssignment.VIDEO_COMMENTS && (job.CollectionStartedAtUtc != null ||
                    job.Page > 1 || job.State == "Completed" || job.State == "Unavailable" || job.State == "Failed")))
            .SortByDescending(job => job.CreatedAtUtc).ThenByDescending(job => job.Id).FirstOrDefaultAsync(ct);
        if (batch is null)
        {
            return count > 0 ? "Partial" : "NotCollected";
        }
        if (batch.State == "Unavailable")
        {
            return "Unavailable";
        }
        if (batch.State != "Completed" || await jobs.Find(job => job.StreamerId == streamerId &&
            job.Bvid == bvid && job.StatisticsBatchId == batch.StatisticsBatchId && job.DirectoryJobId == batch.DirectoryJobId &&
            job.Kind == PlatformCollectionAssignment.VIDEO_REPLIES && job.State != "Completed").AnyAsync(ct))
        {
            return "Partial";
        }
        var threads = context.Collection<PlatformCommentThread>(PlatformCommentThread.COLLECTION);
        var outstanding = await threads.Find(row => row.StreamerId == streamerId && row.Aid == batch.Aid &&
            row.ReplyCount != 0 && (row.LastCheckedAtUtc == null ||
                row.ReplyCount != null && row.ReplyCount != row.ScannedReplyCount)).AnyAsync(ct);
        return outstanding ? "Partial" : "Complete";
    }

    private Task<PlatformArchivePage<ArchivedVideoComment>> CommentsPageAsync(FilterDefinition<VideoCommentVersion> scope,
        int page, CancellationToken ct) => PageAsync(Latest(scope).SortByDescending(item => item.PublishedAtUtc)
            .ThenBy(item => item.Rpid).ThenBy(item => item.StreamerId).ThenBy(item => item.Bvid), page, ct);

    private IAggregateFluent<ArchivedVideoComment> Latest(FilterDefinition<VideoCommentVersion> scope) =>
        Versions.Aggregate(new AggregateOptions { AllowDiskUse = true }).Match(scope)
            .SortByDescending(row => row.Comment.ObservedAtUtc).ThenByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id)
            .AppendStage<BsonDocument>(new BsonDocument("$group", new BsonDocument
            {
                { "_id", new BsonDocument { { "s", "$Comment.StreamerId" }, { "v", "$Comment.Bvid" }, { "r", "$Comment.Rpid" } } },
                { "comment", new BsonDocument("$first", "$Comment") }
            }))
            .AppendStage<ArchivedVideoComment>(new BsonDocument("$replaceWith", "$comment"));

    private static async Task<PlatformArchivePage<T>> PageAsync<T>(IAggregateFluent<T> pipeline, int page, CancellationToken ct)
    {
        if (page is < 1 or > int.MaxValue / PAGE_SIZE)
        {
            throw Invalid();
        }
        var offset = (page - 1) * PAGE_SIZE;
        var slice = PipelineDefinition<T, T>.Create([new BsonDocument("$skip", offset), new BsonDocument("$limit", PAGE_SIZE)]);
        var result = await pipeline.Facet(AggregateFacet.Create("items", slice),
            AggregateFacet.Create("total", new EmptyPipelineDefinition<T>().Count())).SingleAsync(ct);
        var items = result.Facets[0].Output<T>();
        var count = result.Facets[1].Output<AggregateCountResult>().SingleOrDefault()?.Count ?? 0;
        return new(items, page, PAGE_SIZE, count, (long)offset + PAGE_SIZE < count ? page + 1 : null);
    }

    private static FilterDefinition<VideoCommentVersion> Scope(string? streamerId, string? bvid)
    {
        var scope = Filter.Empty;
        if (streamerId is not null)
        {
            scope &= Filter.Eq(row => row.Comment.StreamerId, streamerId);
        }
        if (bvid is not null)
        {
            scope &= Filter.Eq(row => row.Comment.Bvid, bvid);
        }
        return scope;
    }

    private static FilterDefinition<VideoCommentVersion> RealComments => Filter.Ne(row => row.Comment.IsClearedParent, true);

    private static FilterDefinition<VideoCommentVersion> Visible(DateTime asOfUtc) =>
        Filter.Lte(row => row.CreatedAtUtc, asOfUtc) & Filter.Lte(row => row.Comment.ObservedAtUtc, asOfUtc);

    private static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
}
