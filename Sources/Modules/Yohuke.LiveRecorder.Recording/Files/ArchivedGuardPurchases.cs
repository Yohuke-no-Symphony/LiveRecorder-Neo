using System.Text.Json.Nodes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Yohuke.DanmuCore.Apis;
using Yohuke.DanmuCore.Apis.Models.Bilibili;
using Yohuke.DanmuCore.Services;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Files;

internal sealed class ArchivedGuardPurchases
{
    private readonly BilibiliGuardPurchaseReconciler reconciler = new();

    internal string? Identify(ArchivedGuardObservation observation)
    {
        if (observation.Purchase is { } purchase &&
            reconciler.Observe(purchase, observation.ObservedAt).Identity is { Length: > 0 } identity)
        {
            return identity;
        }
        return observation.StoredIdentity;
    }

    internal static ArchivedGuardObservation? Read(RecordedEventEnvelope item)
    {
        if (item.Kind != "Guard")
        {
            return null;
        }
        var existing = ReadKey(item);
        var purchase = ParsePurchase(item);
        if (purchase is null && existing is null)
        {
            return null;
        }
        var observedAt = new DateTimeOffset(DateTime.SpecifyKind(item.ReceivedAtUtc, DateTimeKind.Utc));
        return new(item.Sequence, purchase, observedAt, existing);
    }

    private static BilibiliGuardPurchaseMessage? ParsePurchase(RecordedEventEnvelope item)
    {
        if (string.IsNullOrWhiteSpace(item.RawJson) || item.Payload?["roomId"] is not JsonValue room ||
            !room.TryGetValue<string>(out var roomId) || string.IsNullOrWhiteSpace(roomId))
        {
            return null;
        }
        try
        {
            var purchase = BilibiliLiveWebSocket.ParseGuardPurchaseMessage(roomId, JObject.Parse(item.RawJson));
            if (purchase is not null)
            {
                purchase.UserName = "";
            }
            return purchase;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    internal static string? ReadKey(RecordedEventEnvelope item) =>
        item.Payload?["purchaseIdentity"] is JsonValue value &&
        value.TryGetValue<string>(out var key) && !string.IsNullOrWhiteSpace(key) ? key : null;

    internal static void Assign(RecordedEventEnvelope item, string? identity)
    {
        if (identity is not null)
        {
            (item.Payload ??= new())["purchaseIdentity"] = identity;
        }
    }

    internal static void Assign(RecordedEventEnvelope item, IReadOnlyDictionary<long, string>? identities)
    {
        if (item.Kind == "Guard" && identities is not null && identities.TryGetValue(item.Sequence, out var identity))
        {
            Assign(item, identity);
        }
    }
}
