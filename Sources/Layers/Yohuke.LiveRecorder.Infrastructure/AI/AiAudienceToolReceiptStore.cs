using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

internal sealed class AiAudienceToolReceiptStore(IMongoContext context)
{
    private const string COLLECTION = "ai_audience_tool_receipts";
    private IMongoCollection<AiAudienceToolReceipt> Receipts =>
        context.Collection<AiAudienceToolReceipt>(COLLECTION).WithReadPreference(ReadPreference.Primary);

    internal Task EnsureIndexesAsync(CancellationToken cancellationToken) => Receipts.Indexes.CreateManyAsync(
        [
            new(Builders<AiAudienceToolReceipt>.IndexKeys.Ascending(value => value.JobId)
                .Ascending(value => value.WindowKey).Ascending(value => value.NextCursor),
                new CreateIndexOptions { Name = "ai_audience_receipt_cursor" }),
            new(Builders<AiAudienceToolReceipt>.IndexKeys.Ascending(value => value.JobId).Ascending(value => value.EvidenceIds),
                new CreateIndexOptions { Name = "ai_audience_receipt_evidence" })
        ], cancellationToken);

    internal static string PageId(string jobId, string key) => jobId + ":" + key;

    internal Task<AiAudienceToolReceipt?> ReadAsync(string id, CancellationToken cancellationToken) =>
        Receipts.Find(value => value.Id == id).FirstOrDefaultAsync(cancellationToken)!;

    internal Task<string?> ReadRevisionAsync(string jobId, string windowKey, int cursor, CancellationToken cancellationToken) =>
        Receipts.Find(value => value.JobId == jobId && value.WindowKey == windowKey && value.NextCursor == cursor)
            .Project(value => value.Revision).FirstOrDefaultAsync(cancellationToken)!;

    internal async Task<AiAudienceToolReceipt> PublishAsync(AiAudienceToolReceipt receipt, CancellationToken cancellationToken)
    {
        try
        {
            await Receipts.InsertOneAsync(receipt, cancellationToken: cancellationToken);
            return receipt;
        }
        catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await ReadAsync(receipt.Id, cancellationToken) ?? throw new InvalidDataException("A tool receipt was removed.");
        }
    }

    internal async Task<IReadOnlyList<AiAudienceEvidence>> ReadEvidenceAsync(string jobId, IReadOnlySet<string> ids,
        bool canViewAnalytics, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var filters = Builders<AiAudienceToolReceipt>.Filter;
        var filter = filters.Eq(value => value.JobId, jobId) & filters.AnyIn(value => value.EvidenceIds, ids);
        if (!canViewAnalytics)
        {
            filter &= filters.Ne(value => value.RequiresSessionAnalytics, true);
        }
        var receipts = await Receipts.Find(filter).ToListAsync(cancellationToken);
        return receipts.SelectMany(receipt => receipt.Evidence()).Where(evidence => ids.Contains(evidence.Id)).ToArray();
    }

    internal Task DeleteAsync(string jobId, CancellationToken cancellationToken) =>
        Receipts.DeleteManyAsync(value => value.JobId == jobId, cancellationToken);
}
