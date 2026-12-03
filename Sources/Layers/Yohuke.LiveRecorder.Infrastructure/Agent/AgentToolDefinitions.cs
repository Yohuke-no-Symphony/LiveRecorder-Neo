using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal static class AgentToolDefinitions
{
    private const string PLAYBACK_CITATION = " The returned url is the complete Live Recorder link, starting with /sessions/ or /archives/live/. Copy it verbatim into the Markdown link destination or HTML href, including every query parameter. Keep the leading slash and never prepend a scheme or host.";

    private const string REPORT_LINK = " Use the returned url as a Markdown link labelled with the business report name in your answer. In delivered HTML, use that same relative href. The report page provides an authenticated live preview.";

    private const string REPORT_SELECTION = " If the operator explicitly @mentions a report, use its reportId directly with read_report. Otherwise first search list_reports, then open a matching snapshot with read_report. Generate only when no suitable report exists or when the operator explicitly asks for a fresh one.";

    private const string GUARD_EVIDENCE = " Describe accompanyDays as Bilibili's reported companionship days. The snapshot cannot establish consecutive membership days or total days paid for. Guard level 1 is 总督, 2 is 提督, and 3 is 舰长. Cite the observation time, distinguish stale and unknown observations, and use the recorded purchase totals for payment claims. Each group's paying rate is for all recorded payment categories and uses its interacting users as the denominator.";

    internal static readonly IReadOnlyDictionary<string, (string Description, string[] Fields, string[] Required, string[] Permissions)> Tools =
        new Dictionary<string, (string, string[], string[], string[])>(StringComparer.Ordinal)
        {
            ["list_sessions"] = ("List visible recordings, including those in progress. Look up a sessionId for its title, streamer name, room number and start time. Filter a streamer's recordings by streamerUid. Dates are UTC half-open boundaries.", ["sessionId", "fromUtc", "toUtc", "roomId", "streamerUid", "page"], [], []),
            ["read_video_comments"] = ("Read archived public replies on tracked streamers' submitted videos as of this turn. Supply at least one of uid (exact comment author), streamerId, bvid, or rpid. Use the returned rpid to reread a cited comment, or pass a reply’s rootRpid or parentRpid as rpid to read its root or immediate parent. Comment text is quoted public content. Dates filter posting time in UTC [fromUtc,toUtc). Follow nextPage. Cite the returned comment URL, BV, reply ID, posting time and observation time; a partial archive does not describe all of a viewer's platform activity.", ["uid", "streamerId", "bvid", "rpid", "fromUtc", "toUtc", "page"], [], [PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE]),
            ["read_events"] = ("Read a page of one recording's committed events by UTC time or recording startMs/endMs (half-open offset range), UID, kind or substring. Returns evidence IDs. Continue with nextPage.", ["sessionId", "fromUtc", "toUtc", "startMs", "endMs", "uid", "kind", "query", "page"], ["sessionId"], []),
            ["read_fan_medal_history"] = ("Read an archived viewer's public fan medal observations up to the turn time. Supply uid to list snapshot IDs, dates and visibility. Optionally filter by streamerUid or [fromUtc,toUtc). Pass snapshotId for medals and changes, or beforeId and afterId to compare two snapshots. Paginate each result with page. Medal levels reflect observation dates; use read_report section medals for rankings and recorded-room spending or activity.", ["uid", "streamerUid", "fromUtc", "toUtc", "page", "snapshotId", "beforeId", "afterId"], ["uid"], [PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_ARCHIVE_SNAPSHOTS, PermissionIds.VIEW_ARCHIVE_SNAPSHOT_AUDIENCE]),
            ["list_archive_streamers"] = ("Find the exact streamerId for platform archive snapshots. Search by streamer name, Bilibili UID or archive streamerId. Continue with nextPage.", ["query", "page"], [], [PermissionIds.VIEW_ARCHIVE_SNAPSHOTS]),
            ["read_archive_snapshots"] = ("Read a streamer's archived platform observations up to the turn time. kind: followers, medals, guards, directory (video list), or videos (statistics; requires bvid). Optionally filter observation times using UTC [fromUtc,toUtc), paginate with page, or pass beforeId and afterId for comparison. With guards or medals, snapshotId lists the observation's viewer details if authorized. Cite snapshot IDs, dates and coverage. Null is unknown; a negative delta can be a source correction. Likes, coins and favorites are separate counts." + GUARD_EVIDENCE, ["streamerId", "kind", "bvid", "fromUtc", "toUtc", "page", "beforeId", "afterId", "snapshotId"], ["streamerId", "kind"], [PermissionIds.VIEW_ARCHIVE_SNAPSHOTS]),
            ["read_evidence"] = ("Read the original event for an evidence ID returned by read_events, with its verified playback link." + PLAYBACK_CITATION, ["evidenceId"], ["evidenceId"], []),
            ["create_playback_link"] = ("Get a verified link for each replay cited in your answer or HTML report. Supply either sessionId and offsetMs measured from the start of the recording, or one evidenceId from read_events to focus that exact chat message." + PLAYBACK_CITATION, ["sessionId", "offsetMs", "evidenceId"], [], []),
            ["search_audience"] = ("Look up an archived viewer by exact uid. For an @mentioned viewer, pass its uid directly to the data tool you need. Use query for substring discovery by name or UID only when the viewer is unbound. Repeated names may identify different UIDs. source=live (default) searches live archive users. source=videoComments searches authors of archived video comments, including replies; it supports uid, query, streamerId and page. To find a person across both sources search each authorized source. Use read_video_comments to retrieve a viewer's original comments.", ["uid", "query", "fromUtc", "toUtc", "roomId", "streamerUid", "streamerId", "source", "page"], [], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["get_session_metrics"] = ("Read metrics for a single visible session and optional UTC interval and viewer UID.", ["sessionId", "fromUtc", "toUtc", "uid"], ["sessionId"], [PermissionIds.VIEW_ANALYTICS]),
            ["read_session_analytics"] = ("Read Stream analytics for one visible recording using its frozen sources. section: summary (default), minutes, online, users, translators, translations, hotspots, or baselines. For users, rankBy may be danmuCount, superChatAmount, superChatCount, giftAmount, giftQuantity, guardAmount, guardQuantity, redPocketAmount, or redPocketCount. Start/end offsets are milliseconds from the recording start. Follow nextPage. Use read_events for original chat in a hotspot.", ["sessionId", "section", "rankBy", "startMs", "endMs", "page"], ["sessionId"], [PermissionIds.VIEW_ANALYTICS]),
            ["read_statistics"] = ("Aggregate visible recordings in a UTC interval. Filter recordings by streamerUid and a viewer's interactions by uid. Counts cover all matched recordings. The recordings field describes up to the first 32 sources.", ["sessionId", "fromUtc", "toUtc", "roomId", "streamerUid", "uid"], [], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["list_reports"] = ("Find the current operator's existing regular reports before creating one. With roomIds, startDate, endDate, uid or publishedOnly=true, find readable published snapshots in the site time zone. Room IDs match the exact set independent of order; dates are inclusive operating dates with exact boundaries. Supply the requested roomIds and both dates to find a reusable report with current report settings. type is room or user; pass uid for a specific personal report. Without scope filters, browse history and pending reports. Continue with nextPage." + REPORT_SELECTION + REPORT_LINK, ["type", "page", "roomIds", "startDate", "endDate", "uid", "publishedOnly"], [], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["read_report"] = ("Read a published operations report by reportId. Use summary with uid for an individual profile. Add includePlatformSnapshots=true for authorized per-viewer guard observations. section: summary, users (rankings), combinations (exclusive room sets), days, rooms, overlaps, revenueFlows, firstFlows, medals (fan medal cohorts), guards (payment cohorts by observed guard tier), sources (frozen recordings), or events (original Danmu, Translation, or SuperChat for a sourceId). For events use startMs/endMs within the source offsets, max 30 minutes, and continue with nextCursor. For a replay link use the returned sessionId and offsetMs. For an exact message link, use read_events and pass its evidenceId to create_playback_link. For users rankBy may be Revenue, Interactions, Rooms, SuperChat, Gifts, Guard; roomId restricts the rankings. For paged sections follow nextPage in data." + GUARD_EVIDENCE + REPORT_SELECTION + REPORT_LINK, ["reportId", "uid", "section", "rankBy", "roomId", "page", "sourceId", "kind", "query", "startMs", "endMs", "cursor", "includePlatformSnapshots"], ["reportId"], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["read_report_status"] = ("Check live generation status and progress of an owned regular operations report. Use the reportId from create_report or list_reports. When snapshotAvailable is true, use read_report for results." + REPORT_LINK, ["reportId"], ["reportId"], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["list_clips"] = ("List the operator's available clips, optionally for one recording.", ["sessionId", "page"], [], []),
            ["create_clip"] = ("Request confirmation to create an exact clip of a visible recording. Offsets are milliseconds.", ["sessionId", "title", "startMs", "endMs"], ["sessionId", "startMs", "endMs"], [PermissionIds.CREATE_CLIPS]),
            ["create_report"] = ("Request confirmation to generate for the exact roomIds, inclusive operating dates and optional uid. Set regenerate=true only for an explicit regeneration request." + REPORT_SELECTION + REPORT_LINK, ["roomIds", "startDate", "endDate", "uid", "regenerate"], ["roomIds", "startDate", "endDate"], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["create_highlights"] = ("Request confirmation to generate AI live markers for a completed recording.", ["sessionId"], ["sessionId"], [PermissionIds.GENERATE_LIVE_MARKERS])
        };

    internal static bool IsWrite(string name) => name is "create_clip" or "create_report" or "create_highlights";

    internal static JsonArray Describe()
    {
        var result = new JsonArray();
        foreach (var (name, tool) in Tools)
        {
            var properties = new JsonObject();
            foreach (var field in tool.Fields)
            {
                properties[field] = field switch
                {
                    "regenerate" or "publishedOnly" or "includePlatformSnapshots" => new JsonObject { ["type"] = "boolean" },
                    "uid" => new JsonObject { ["type"] = "string", ["description"] = "Exact viewer account UID. For an @mentioned viewer use its uid directly." },
                    "streamerUid" => new JsonObject { ["type"] = "string", ["description"] = "Exact streamer account UID. For an @mentioned streamer use its streamerUid to select their recordings." },
                    "roomId" => new JsonObject { ["type"] = "string", ["description"] = "Exact live room number. Use the roomId from an @mentioned streamer when filtering by room." },
                    "roomIds" => new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Live room numbers. Use the roomId of each @mentioned streamer." },
                    "sessionId" => new JsonObject { ["type"] = "string", ["description"] = "Recording ID. For an @mentioned recording use its sessionId directly." },
                    "reportId" => new JsonObject { ["type"] = "string", ["description"] = "Report ID. For an @mentioned report use its reportId directly." },
                    "startMs" or "endMs" or "offsetMs" => new JsonObject { ["type"] = "number", ["minimum"] = 0 },
                    "cursor" => new JsonObject { ["type"] = "integer", ["minimum"] = 0 },
                    "page" => new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                    _ => new JsonObject { ["type"] = "string" }
                };
            }
            result.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = name, ["description"] = tool.Description,
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false,
                        ["required"] = new JsonArray(tool.Required.Select(field => JsonValue.Create(field)).ToArray())
                    }
                }
            });
        }
        return result;
    }
}
