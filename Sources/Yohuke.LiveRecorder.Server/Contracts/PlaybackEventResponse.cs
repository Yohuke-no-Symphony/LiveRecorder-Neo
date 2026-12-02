using System.Globalization;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Server.Contracts;

internal static class PlaybackEventResponse
{
    internal static void Prepare(IEnumerable<RecordedEventEnvelope> items)
    {
        foreach (var item in items)
        {
            if (item.Kind == "Gap")
            {
                item.Text = LocalizedText.Format(item.TextCode, item.Text, item.TextArguments);
            }
            else if (item.Kind == "Danmu" && item.Payload is { } danmu)
            {
                FormatUid(danmu, "replyUid");
            }
            else if (item.Kind == "RedPocket" && item.Payload?["redPocket"] is JsonObject pocket)
            {
                FormatUid(pocket, "senderUid");
                if (pocket["winners"] is JsonArray winners)
                {
                    foreach (var winner in winners.OfType<JsonObject>())
                    {
                        FormatUid(winner, "uid");
                    }
                }
            }
        }
    }

    private static void FormatUid(JsonObject owner, string field)
    {
        if (owner[field] is JsonValue value && value.TryGetValue<long>(out var uid) && uid > 0)
        {
            owner[field] = uid.ToString(CultureInfo.InvariantCulture);
        }
    }
}
