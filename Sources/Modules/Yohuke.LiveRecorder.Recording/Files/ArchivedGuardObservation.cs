using Yohuke.DanmuCore.Apis.Models.Bilibili;

namespace Yohuke.LiveRecorder.Infrastructure.Files;

internal sealed record ArchivedGuardObservation(long Sequence, BilibiliGuardPurchaseMessage? Purchase,
    DateTimeOffset ObservedAt, string? StoredIdentity)
{
    internal long EstimatedSize => 128 + (StoredIdentity?.Length ?? 0) * 2L +
        (Purchase is null ? 0 : (Purchase.RoomId.Length + Purchase.MessageId.Length + Purchase.TransactionId.Length + Purchase.Command.Length) * 2L);
}
