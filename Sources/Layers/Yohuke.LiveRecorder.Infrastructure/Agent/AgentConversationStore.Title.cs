using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    /// <summary>由所有者设置标题，之后的模型结果只能登记用量。</summary>
    public async Task<AgentConversation> RenameAsync(string owner, string id, string title, CancellationToken ct)
    {
        title = title.Trim();
        if (title.Length is 0 or > 120 || title.Any(char.IsControl))
        {
            throw Invalid();
        }
        await using var guard = await LockAsync(ct);
        await OwnedAsync(id, owner, ct);
        return await Conversations.FindOneAndUpdateAsync(c => c.Id == id && c.OwnerId == owner && !c.Deleted,
            Builders<AgentConversation>.Update.Set(c => c.Title, title).Set(c => c.TitleState, "Manual")
                .Set(c => c.UpdatedAtUtc, DateTime.UtcNow),
            new FindOneAndUpdateOptions<AgentConversation> { ReturnDocument = ReturnDocument.After }, ct);
    }

    private async Task<bool> ClaimTitleAsync(string chat, string turn, string token, CancellationToken ct)
    {
        var changed = await Conversations.UpdateOneAsync(c => c.Id == chat && !c.Deleted && c.TitleState == "Pending",
            Builders<AgentConversation>.Update.Set(c => c.TitleState, "Requested").Set(c => c.TitleTurnId, turn)
                .Set(c => c.TitleLeaseHash, Hash(token)).Set(c => c.TitleLeaseUntilUtc, DateTime.UtcNow.AddMinutes(1)),
            cancellationToken: ct);
        return changed.ModifiedCount == 1;
    }

    private static FilterDefinition<AgentConversation> TitleLease(string worker, string turn, string token)
    {
        var digest = Hash(token);
        var now = DateTime.UtcNow;
        return Builders<AgentConversation>.Filter.Where(c => c.WorkerId == worker && c.TitleTurnId == turn &&
            c.TitleLeaseHash == digest && c.TitleLeaseUntilUtc > now && !c.Deleted);
    }

    /// <summary>登记一次标题调用的独立用量，在仍使用自动标题时应用结果。</summary>
    public async Task FinishTitleAsync(string worker, string turn, string token, string? title,
        int? promptTokens, int? completionTokens, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        var filter = TitleLease(worker, turn, token);
        var chat = await Conversations.Find(filter).FirstOrDefaultAsync(ct) ?? throw Conflict();
        var update = Builders<AgentConversation>.Update.Set(c => c.TitleLeaseHash, null).Set(c => c.TitleLeaseUntilUtc, null)
            .Set(c => c.TitlePromptTokens, promptTokens >= 0 ? promptTokens : null)
            .Set(c => c.TitleCompletionTokens, completionTokens >= 0 ? completionTokens : null);
        if (chat.TitleState == "Requested")
        {
            var result = Title((title ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
            update = update.Set(c => c.TitleState, result.Length == 0 ? "Fallback" : "Automatic");
            if (result.Length > 0)
            {
                update = update.Set(c => c.Title, result).Set(c => c.UpdatedAtUtc, DateTime.UtcNow);
            }
        }
        await Conversations.UpdateOneAsync(filter, update, cancellationToken: ct);
    }
}
