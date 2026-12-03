using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Yohuke.LiveRecorder.Agent;

internal sealed partial class AgentPlaybackCitations(JsonObject issued)
{
    private const string ORIGIN = """(?:(?i:https?):)?//[^/?#\s<>"'()`\\]+""";
    private const string PLAYBACK_PATH = """(?<path>/(?:sessions|archives/live)/(?:[^\s<>"'()`\\]|\\u0026)+)""";

    internal static AgentPlaybackCitations Restore(JsonObject journal, JsonArray? priorUrls)
    {
        if (journal["playbackUrls"] is JsonObject saved)
        {
            return new(saved);
        }
        var issued = new JsonObject();
        var draftOffset = journal["draft"]?.GetValue<string>().Length ?? 0;
        foreach (var url in priorUrls ?? [])
        {
            issued[url!.GetValue<string>()] = draftOffset;
        }
        journal["playbackUrls"] = issued;
        return new(issued);
    }

    internal void Record(string tool, JsonNode? result, int draftOffset)
    {
        if (tool is "create_playback_link" or "read_evidence" && result is JsonObject receipt &&
            receipt["url"]?.GetValue<string>() is { } path &&
            (path.StartsWith("/sessions/", StringComparison.Ordinal) || path.StartsWith("/archives/live/", StringComparison.Ordinal)))
        {
            issued.TryAdd(path, draftOffset);
        }
    }

    internal string Markdown(string draft, bool complete = false)
    {
        if (issued.Count == 0)
        {
            return draft;
        }
        // The coordinator can only append to a published draft. Wait for the entire destination before sending it.
        if (!complete && PendingDestination().Match(draft) is { Success: true } pending &&
            issued.Any(link => link.Value!.GetValue<int>() <= pending.Index))
        {
            draft = draft[..pending.Index];
        }
        return MarkdownDestination().Replace(draft, match =>
        {
            var path = WebUtility.HtmlDecode(match.Groups["path"].Value);
            return issued[path] is JsonValue offset && offset.GetValue<int>() <= match.Index
                ? match.Groups["angle"].Value + path : match.Value;
        });
    }

    internal byte[] Html(byte[] source)
    {
        if (issued.Count == 0 || source.AsSpan().IndexOf("/sessions/"u8) < 0 && source.AsSpan().IndexOf("/archives/live/"u8) < 0)
        {
            return source;
        }
        var html = Encoding.UTF8.GetString(source);
        var normalized = HtmlDestination().Replace(html, match =>
        {
            var path = match.Groups["path"].Value;
            var decoded = WebUtility.HtmlDecode(path.Replace("\\u0026", "&", StringComparison.Ordinal));
            return issued.ContainsKey(decoded) ? match.Groups["prefix"].Value + path : match.Value;
        });
        return normalized.Length == html.Length ? source : Encoding.UTF8.GetBytes(normalized);
    }

    [GeneratedRegex("""(?<=\]\()<?[^\s)]*\z""")]
    private static partial Regex PendingDestination();

    [GeneratedRegex("""(?<=\]\()(?<angle><)?(?:""" + ORIGIN + ")?" + PLAYBACK_PATH + """(?=>?\))""")]
    private static partial Regex MarkdownDestination();

    [GeneratedRegex("""(?<prefix>["'`]|(?i:\bhref)\s*=\s*)""" + ORIGIN + PLAYBACK_PATH + """(?=[\s<>"'`\\]|\z)""")]
    private static partial Regex HtmlDestination();
}
