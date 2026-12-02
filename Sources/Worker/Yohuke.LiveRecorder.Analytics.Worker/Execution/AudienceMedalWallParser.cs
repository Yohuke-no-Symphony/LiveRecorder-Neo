using System.Globalization;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal static class AudienceMedalWallParser
{
    internal static AudienceMedalWorkerResult Parse(JsonElement root, string requestedUid, string accountUid)
    {
        if (!Integer(root, "code", out var code))
        {
            return new("Failed", [], "InvalidResponse");
        }
        if (code is -101 or -111)
        {
            return new("AccountUnavailable", []);
        }
        if (code is -352 or -412 or -509 or 412 or 429)
        {
            return new("RateLimited", []);
        }
        if (code != 0 || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return new("Failed", [], "ApiError");
        }
        var closed = Flag(data, "close_space_medal");
        var onlyWorn = Flag(data, "only_show_wearing");
        if (closed == true)
        {
            return new("Hidden", []);
        }
        var requireVisibilityFlags = requestedUid == accountUid;
        if (data.TryGetProperty("uid", out _))
        {
            if (!Integer(data, "uid", out var uid))
            {
                return new("Failed", [], "InvalidResponse");
            }
            var identity = uid.ToString(CultureInfo.InvariantCulture);
            if (identity != accountUid && identity != requestedUid)
            {
                return new("Failed", [], "InvalidResponse");
            }
            requireVisibilityFlags |= identity == accountUid;
        }
        if (requireVisibilityFlags && (closed is null || onlyWorn is null))
        {
            return new("Failed", [], "VisibilityUnknown");
        }
        if (!data.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return new("Failed", [], "InvalidResponse");
        }
        var medals = new Dictionary<string, AudienceMedalWorkerBadge>(StringComparer.Ordinal);
        var partial = closed is null || onlyWorn is null || Flag(data, "has_more") == true;
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("medal_info", out var info)
                || !Integer(info, "target_id", out var uid) || uid <= 0 || !Integer(info, "level", out var level)
                || level is <= 0 or > AudienceMedalWorkerResult.MAX_LEVEL
                || Text(info, "medal_name") is not { Length: > 0 and <= AudienceMedalWorkerResult.MAX_NAME_LENGTH } name
                || string.IsNullOrWhiteSpace(name))
            {
                partial = true;
                continue;
            }
            var wearing = Flag(info, "wearing_status") == true;
            if (onlyWorn == true && !wearing)
            {
                continue;
            }
            var id = uid.ToString(CultureInfo.InvariantCulture);
            var streamer = Text(item, "target_name") ?? "";
            if (streamer.Length > AudienceMedalWorkerResult.MAX_NAME_LENGTH || medals.Count >= AudienceMedalWorkerResult.MAX_MEDALS
                || !medals.TryAdd(id, new(id, streamer, name, (int)level, wearing)))
            {
                partial = true;
            }
        }
        var countKnown = Integer(data, "count", out var count);
        var totalKnown = Integer(data, "total", out var total);
        partial |= countKnown && count != medals.Count || totalKnown && total != medals.Count;
        partial |= !countKnown && !totalKnown && Flag(data, "has_more") != false;
        return new(onlyWorn == true ? "WornOnly" : partial ? "Partial" : "Complete", medals.Values.ToArray());
    }

    private static string? Text(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Flag(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var value))
        {
            return null;
        }
        if (value.ValueKind is JsonValueKind.False or JsonValueKind.True)
        {
            return value.GetBoolean();
        }
        return value.ToString() switch { "1" => true, "0" => false, _ => null };
    }

    private static bool Integer(JsonElement item, string property, out long number)
    {
        number = 0;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value)
            && value.ValueKind is JsonValueKind.Number or JsonValueKind.String
            && long.TryParse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
    }
}
