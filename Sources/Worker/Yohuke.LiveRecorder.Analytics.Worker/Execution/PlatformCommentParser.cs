using System.Globalization;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using static Yohuke.LiveRecorder.Analytics.Contracts.PlatformCollectionAssignment;
using static Yohuke.LiveRecorder.Analytics.Worker.Execution.PlatformCollectionJson;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal static class PlatformCommentParser
{
    private const string OFFSET_PREFIX = "offset:";
    private const string NEXT_PREFIX = "next:";
    private const int MAX_CURSOR_LENGTH = 2048;
    private const int MAX_EMOTICON_JSON_BYTES = 16 * 1024;

    internal static bool ValidAssignment(PlatformCollectionAssignment lease)
    {
        if (!IsBvid(lease.Bvid) || !IsPositiveId(lease.Aid))
        {
            return false;
        }
        if (lease.Kind == VIDEO_REPLIES)
        {
            return IsPositiveId(lease.RootRpid) && lease.CommentCursor is null && lease.PageSize == COMMENT_PAGE_SIZE;
        }
        return lease.RootRpid is null && lease.PageSize == COMMENT_ROOT_PAGE_SIZE &&
            (lease.Page == 1 ? lease.CommentCursor is null : ValidCursor(lease.CommentCursor));
    }

    internal static Dictionary<string, object?> RootParameters(PlatformCollectionAssignment lease)
    {
        var cursor = lease.CommentCursor;
        var offset = cursor?.StartsWith(OFFSET_PREFIX, StringComparison.Ordinal) == true ? cursor[OFFSET_PREFIX.Length..] : "";
        return new()
        {
            ["type"] = 1,
            ["oid"] = lease.Aid,
            ["mode"] = 2,
            ["next"] = cursor?.StartsWith(NEXT_PREFIX, StringComparison.Ordinal) == true ? cursor[NEXT_PREFIX.Length..] : "0",
            ["pagination_str"] = JsonSerializer.Serialize(new { offset }),
            ["ps"] = lease.PageSize,
            ["plat"] = 1,
            ["web_location"] = 1315875
        };
    }

    internal static PlatformCollectionResult Parse(JsonElement data, PlatformCollectionAssignment lease, DateTime observed,
        Action<string>? reportInvalid)
    {
        if (data.TryGetProperty("is_risk", out var risk) && risk.ValueKind == JsonValueKind.True ||
            Text(data, "v_voucher") is { Length: > 0 })
        {
            return new("RateLimited", lease.Kind, observed, Error: "PlatformCooldown");
        }
        if (!data.TryGetProperty("replies", out var replies) || replies.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
        {
            return Invalid("data.replies");
        }
        var length = replies.ValueKind == JsonValueKind.Array ? replies.GetArrayLength() : 0;
        if (length > lease.PageSize)
        {
            return Invalid("data.replies.length");
        }
        bool hasMore;
        string? nextCursor = null;
        long? reportedRootCount = null;
        if (lease.Kind == VIDEO_COMMENTS)
        {
            if (Object(data, "cursor") is not { } cursor || !cursor.TryGetProperty("is_end", out var end) ||
                end.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return Invalid("data.cursor.is_end");
            }
            hasMore = !end.GetBoolean();
            reportedRootCount = Count(cursor, "all_count");
            if (hasMore)
            {
                if (length == 0)
                {
                    return Invalid("data.replies");
                }
                var offset = Object(cursor, "pagination_reply") is { } pagination ? Text(pagination, "next_offset") : null;
                nextCursor = !string.IsNullOrEmpty(offset) ? OFFSET_PREFIX + offset : NEXT_PREFIX + Id(cursor, "next");
                if (!ValidCursor(nextCursor) || nextCursor == lease.CommentCursor)
                {
                    return Invalid("data.cursor.next");
                }
            }
        }
        else
        {
            if (Object(data, "page") is not { } page || Number(page, "num") != lease.Page ||
                Number(page, "size") != lease.PageSize || Count(page, "count") is not { } count)
            {
                return Invalid("data.page");
            }
            if (Object(data, "root") is { } root && (Id(root, "rpid") != lease.RootRpid || Id(root, "oid") != lease.Aid))
            {
                return Invalid("data.root");
            }
            if (length == 0 && (long)(lease.Page - 1) * lease.PageSize < count)
            {
                return Invalid("data.replies");
            }
            hasMore = (long)lease.Page * lease.PageSize < count;
        }
        var items = new Dictionary<string, PlatformCommentItem>(StringComparer.Ordinal);
        foreach (var row in Rows(data, replies, lease.Kind == VIDEO_COMMENTS && lease.Page == 1))
        {
            var rpid = Id(row, "rpid");
            var member = Object(row, "member");
            var uid = Id(row, "mid");
            var name = member is { } author ? Text(author, "uname") ?? "" : "";
            var content = Object(row, "content") ?? default;
            var text = Text(content, "message");
            var root = Id(row, "root");
            var parent = Id(row, "parent");
            if (rpid is null || uid is null || Id(row, "oid") != lease.Aid || name.Length > 128 ||
                row.TryGetProperty("type", out _) && Number(row, "type") != 1 ||
                member is { } identity && Id(identity, "mid") is { } memberUid && memberUid != uid ||
                text is null || Number(row, "ctime") is not { } timestamp || timestamp is < 1 or > 253402300799 ||
                root != lease.RootRpid || (root is null ? parent is not null : parent is null || root == rpid || parent == rpid))
            {
                return Invalid("data.replies.item");
            }
            if (text.Length > 4096)
            {
                return new("Failed", lease.Kind, observed, Error: "CommentTooLong");
            }
            items.TryAdd(rpid, new(rpid, uid, name, text, DateTimeOffset.FromUnixTimeSeconds(timestamp).UtcDateTime,
                root, parent, Count(row, "like"), Count(row, "rcount") ?? Count(row, "count"), ParseEmoticons(content, text)));
        }
        if (items.Count > lease.PageSize + (lease.Kind == VIDEO_COMMENTS && lease.Page == 1 ? MAX_PINNED_COMMENTS : 0))
        {
            return Invalid("data.top");
        }
        if (lease.Page == 1 && items.Count == 0 && reportedRootCount > 0)
        {
            return new("Unavailable", lease.Kind, observed, Error: "VisibilityUnavailable");
        }
        return new("Complete", lease.Kind, observed, Comments: new(lease.Aid!, lease.RootRpid, lease.Page, lease.PageSize,
            hasMore, items.Values.ToArray(), nextCursor));

        PlatformCollectionResult Invalid(string field)
        {
            reportInvalid?.Invoke(field);
            return new("Failed", lease.Kind, observed, Error: "InvalidResponse");
        }
    }

    private static PlatformCommentEmoticon[]? ParseEmoticons(JsonElement content, string message)
    {
        if (Object(content, "emote") is not { } emote)
        {
            return null;
        }
        var images = new SortedDictionary<string, PlatformCommentEmoticon>(StringComparer.Ordinal);
        foreach (var property in emote.EnumerateObject())
        {
            var marker = property.Name;
            if (PlatformCommentEmoticon.IsMarker(marker) && message.Contains(marker, StringComparison.Ordinal) &&
                PlatformCommentEmoticon.NormalizeUrl(Text(property.Value, "url")) is { } url)
            {
                images.TryAdd(marker, new(marker, url));
            }
        }
        var result = new List<PlatformCommentEmoticon>();
        var remainingBytes = MAX_EMOTICON_JSON_BYTES;
        foreach (var image in images.Values.Take(PlatformCommentEmoticon.MAX_COUNT))
        {
            remainingBytes -= JsonSerializer.SerializeToUtf8Bytes(image).Length + 1;
            if (remainingBytes < 0)
            {
                break;
            }
            result.Add(image);
        }
        return result.ToArray();
    }

    private static IEnumerable<JsonElement> Rows(JsonElement data, JsonElement replies, bool includePinned)
    {
        if (replies.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in replies.EnumerateArray())
            {
                yield return row;
            }
        }
        if (!includePinned)
        {
            yield break;
        }
        if (data.TryGetProperty("top_replies", out var pinned) && pinned.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in pinned.EnumerateArray())
            {
                yield return row;
            }
        }
        if (Object(data, "top") is { } top)
        {
            foreach (var property in top.EnumerateObject())
            {
                if (property.Name is "upper" or "admin" or "vote" && property.Value.ValueKind == JsonValueKind.Object)
                {
                    yield return property.Value;
                }
            }
        }
    }

    private static bool ValidCursor(string? cursor) => cursor is { Length: > 0 and <= MAX_CURSOR_LENGTH } &&
        ((cursor.StartsWith(OFFSET_PREFIX, StringComparison.Ordinal) && cursor.Length > OFFSET_PREFIX.Length) ||
        (cursor.StartsWith(NEXT_PREFIX, StringComparison.Ordinal) && IsPositiveId(cursor[NEXT_PREFIX.Length..])));

    private static bool IsPositiveId(string? id) => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && value > 0 && value.ToString(CultureInfo.InvariantCulture) == id;
}
