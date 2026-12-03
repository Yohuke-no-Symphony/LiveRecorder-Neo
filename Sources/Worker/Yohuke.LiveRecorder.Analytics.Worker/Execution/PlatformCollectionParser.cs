using System.Globalization;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using static Yohuke.LiveRecorder.Analytics.Worker.Execution.PlatformCollectionJson;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal static class PlatformCollectionParser
{
    internal static PlatformCollectionResult Parse(JsonElement root, PlatformCollectionAssignment assignment, DateTime observedAtUtc)
    {
        var code = Number(root, "code");
        if (code is -352 or -412 or -429 or -509)
        {
            return Result("RateLimited", assignment, observedAtUtc, "PlatformCooldown");
        }
        if (assignment.Kind == PlatformCollectionAssignment.VIDEO_STATISTICS && code is -404 or -403 or 62002 or 62004 or 62012)
        {
            return Result("Unavailable", assignment, observedAtUtc, "VideoUnavailable");
        }
        if (code is null)
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        if (code != 0)
        {
            var error = code == -101 ? assignment.Kind == PlatformCollectionAssignment.VIDEO_DIRECTORY
                ? "AccountUnavailable" : "AuthenticationRequired" : "ApiError";
            return Result("Failed", assignment, observedAtUtc, error);
        }
        if (Object(root, "data") is not { } data)
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        return assignment.Kind switch
        {
            PlatformCollectionAssignment.FOLLOWERS => Followers(data, assignment, observedAtUtc),
            PlatformCollectionAssignment.VIDEO_DIRECTORY => Directory(data, assignment, observedAtUtc),
            PlatformCollectionAssignment.VIDEO_STATISTICS => Statistics(data, assignment, observedAtUtc),
            _ => Result("Failed", assignment, observedAtUtc, "InvalidAssignment")
        };
    }

    private static PlatformCollectionResult Followers(JsonElement data, PlatformCollectionAssignment assignment, DateTime observedAtUtc)
    {
        if (Object(data, "card") is not { } card || Id(card, "mid") != assignment.StreamerUid ||
            Count(data, "follower") is not { } count)
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        return new("Complete", assignment.Kind, observedAtUtc, FollowerCount: count);
    }

    private static PlatformCollectionResult Directory(JsonElement data, PlatformCollectionAssignment assignment, DateTime observedAtUtc)
    {
        if (data.TryGetProperty("is_risk", out var risk) && risk.ValueKind == JsonValueKind.True ||
            Text(data, "v_voucher") is { Length: > 0 })
        {
            return Result("RateLimited", assignment, observedAtUtc, "PlatformCooldown");
        }
        if (Object(data, "page") is not { } page || Count(page, "count") is not { } count ||
            Number(page, "pn") != assignment.Page || Number(page, "ps") != assignment.PageSize ||
            Object(data, "list") is not { } list || !list.TryGetProperty("vlist", out var rows))
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        if (rows.ValueKind == JsonValueKind.Null && count == 0)
        {
            return new("Complete", assignment.Kind, observedAtUtc, Directory: new(assignment.Page, assignment.PageSize, 0, []));
        }
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > assignment.PageSize)
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        var videos = new Dictionary<string, PlatformVideoDirectoryItem>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            var bvid = Text(row, "bvid");
            var title = Text(row, "title");
            var owner = Id(row, "mid");
            var hasOwner = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("mid", out _);
            if (!IsBvid(bvid) || Id(row, "aid") is not { } aid || hasOwner && owner != assignment.StreamerUid ||
                title is not { Length: > 0 and <= 512 } || Number(row, "created") is not { } created || created is < 0 or > 253402300799)
            {
                return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
            }
            videos[bvid!] = new(bvid!, aid, assignment.StreamerUid, title, DateTimeOffset.FromUnixTimeSeconds(created).UtcDateTime,
                Cover(Text(row, "pic")), Duration(Text(row, "length")));
        }
        if (count == 0 && videos.Count != 0 || count > 0 && videos.Count == 0 && (long)(assignment.Page - 1) * assignment.PageSize < count)
        {
            return Result("Failed", assignment, observedAtUtc, "IncompleteDirectory");
        }
        return new("Complete", assignment.Kind, observedAtUtc,
            Directory: new(assignment.Page, assignment.PageSize, count, videos.Values.ToArray()));
    }

    private static PlatformCollectionResult Statistics(JsonElement data, PlatformCollectionAssignment assignment, DateTime observedAtUtc)
    {
        if (Text(data, "bvid") != assignment.Bvid || Id(data, "aid") is not { } aid ||
            Object(data, "owner") is not { } owner || Id(owner, "mid") != assignment.StreamerUid ||
            Object(data, "stat") is not { } stat)
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        var video = new PlatformVideoStatistics(assignment.Bvid!, aid, assignment.StreamerUid, Count(stat, "view"),
            Count(stat, "like"), Count(stat, "coin"), Count(stat, "favorite"), Count(stat, "reply"));
        if (video.ViewCount is null && video.LikeCount is null && video.CoinCount is null && video.FavoriteCount is null && video.CommentCount is null)
        {
            return Result("Failed", assignment, observedAtUtc, "InvalidResponse");
        }
        return new("Complete", assignment.Kind, observedAtUtc, Video: video);
    }

    private static string? Cover(string? value)
    {
        if (value?.StartsWith("//", StringComparison.Ordinal) == true)
        {
            value = "https:" + value;
        }
        return value is { Length: <= 2048 } && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme is "https" or "http" && string.IsNullOrEmpty(uri.UserInfo) ? value : null;
    }

    private static int? Duration(string? value)
    {
        var parts = value?.Split(':');
        if (parts is not { Length: 2 or 3 })
        {
            return null;
        }
        long total = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                number < 0 || index > 0 && number >= 60)
            {
                return null;
            }
            total = total * 60 + number;
            if (total > int.MaxValue)
            {
                return null;
            }
        }
        return (int)total;
    }

    private static PlatformCollectionResult Result(string status, PlatformCollectionAssignment assignment, DateTime observedAtUtc, string error) =>
        new(status, assignment.Kind, observedAtUtc, Error: error);
}
