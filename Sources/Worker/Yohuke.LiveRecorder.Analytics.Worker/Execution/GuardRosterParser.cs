using System.Globalization;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal static class GuardRosterParser
{
    internal static GuardRosterPage Parse(JsonElement root, GuardRosterAssignment assignment)
    {
        var code = Number(root, "code");
        if (code is -352 or -412 or -429 or -509)
        {
            return new("RateLimited", assignment.Page, null, null, []);
        }
        if (code != 0 || Object(root, "data") is not { } data || Object(data, "info") is not { } info ||
            Number(info, "page") is not { } pages || pages is < 0 or > GuardRosterAssignment.MAX_PAGES ||
            Number(info, "num") is not { } count || count is < 0 or > GuardRosterAssignment.MAX_PAGES * GuardRosterAssignment.PAGE_SIZE + 3 ||
            Number(info, "now") != assignment.Page || Number(data, "typ") is { } type && type != 1 ||
            count > 0 && (pages == 0 || assignment.Page > pages))
        {
            return Invalid(assignment.Page);
        }
        var hasTop = data.TryGetProperty("top3", out var top) && top.ValueKind == JsonValueKind.Array;
        var hasList = data.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array;
        if ((!hasTop || !hasList) && count != 0 || hasTop && top.GetArrayLength() > 3 ||
            hasList && list.GetArrayLength() > GuardRosterAssignment.PAGE_SIZE ||
            !hasTop && top.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            !hasList && list.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return Invalid(assignment.Page);
        }
        var members = new Dictionary<string, GuardRosterMember>(StringComparer.Ordinal);
        foreach (var row in (hasTop ? top.EnumerateArray().ToArray() : []).Concat(hasList ? list.EnumerateArray().ToArray() : []))
        {
            if (Object(row, "uinfo") is not { } user || Uid(user, "uid") is not { } uid ||
                Uid(row, "ruid") is { } owner && owner != assignment.StreamerUid)
            {
                return Invalid(assignment.Page);
            }
            var identity = Object(user, "base");
            var name = Text(identity, "name")?.Trim() ?? "";
            var avatar = PlatformImageUrl.Normalize(Text(identity, "face"));
            if (name.Length > GuardRosterPage.MAX_NAME_LENGTH)
            {
                return Invalid(assignment.Page);
            }
            var level = Object(user, "guard") is { } guard ? Number(guard, "level") : null;
            var accompany = Number(row, "accompany");
            var rank = Number(row, "rank");
            var member = new GuardRosterMember(uid, name, level is >= 1 and <= 3 ? (int)level : null,
                accompany is >= 0 and <= int.MaxValue ? (int)accompany : null,
                rank is > 0 and <= int.MaxValue ? (int)rank : 0, avatar);
            if (members.TryGetValue(uid, out var previous))
            {
                member = member with
                {
                    UserName = member.UserName.Length > 0 ? member.UserName : previous.UserName,
                    AvatarUrl = member.AvatarUrl ?? previous.AvatarUrl,
                    GuardLevel = member.GuardLevel ?? previous.GuardLevel,
                    AccompanyDays = member.AccompanyDays ?? previous.AccompanyDays
                };
            }
            members[uid] = member;
        }
        if (count == 0 && members.Count != 0 || count > 0 && members.Count == 0)
        {
            return Invalid(assignment.Page);
        }
        return new("Complete", assignment.Page, (int)Math.Max(1, pages), (int)count, members.Values.ToArray());
    }

    private static GuardRosterPage Invalid(int page) => new("Failed", page, null, null, [], "InvalidResponse");

    private static JsonElement? Object(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object &&
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? Text(JsonElement? parent, string name) => parent is { ValueKind: JsonValueKind.Object } item &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number :
            value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static string? Uid(JsonElement parent, string name)
    {
        var uid = Number(parent, name);
        return uid is > 0 ? uid.Value.ToString(CultureInfo.InvariantCulture) : null;
    }
}
