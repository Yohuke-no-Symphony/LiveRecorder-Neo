using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal static class AgentToolDefinitions
{
    internal static readonly IReadOnlyDictionary<string, (string Description, string[] Fields, string[] Required, string[] Permissions)> Tools =
        new Dictionary<string, (string, string[], string[], string[])>(StringComparer.Ordinal)
        {
            ["list_sessions"] = ("List visible recordings, including those in progress. Look up a sessionId for its title, streamer name, room number and start time. Dates are UTC half-open boundaries.", ["sessionId", "fromUtc", "toUtc", "roomId", "page"], [], []),
            ["read_events"] = ("Read a page of one recording's committed events by time, UID, kind or substring. Returns evidence IDs. Continue with nextPage.", ["sessionId", "fromUtc", "toUtc", "uid", "kind", "query", "page"], ["sessionId"], []),
            ["read_evidence"] = ("Read the original event for an evidence ID returned by read_events.", ["evidenceId"], ["evidenceId"], []),
            ["search_audience"] = ("Find archived usernames and UIDs by substring. Repeated names may identify different UIDs.", ["query", "fromUtc", "toUtc", "roomId", "page"], [], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["get_session_metrics"] = ("Read metrics for a single visible session and optional UTC interval and viewer UID.", ["sessionId", "fromUtc", "toUtc", "uid"], ["sessionId"], [PermissionIds.VIEW_ANALYTICS]),
            ["read_statistics"] = ("Aggregate visible recordings in a UTC interval. Pass a UID to inspect one viewer. Counts cover all matched recordings. The recordings field describes up to the first 32 sources.", ["sessionId", "fromUtc", "toUtc", "roomId", "uid"], [], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["list_reports"] = ("List the current operator's existing operations reports.", ["page"], [], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["read_report"] = ("Read an existing report snapshot by ID. With uid, read that report's individual user detail.", ["reportId", "uid"], ["reportId"], [PermissionIds.VIEW_OPERATIONS_ANALYTICS]),
            ["list_clips"] = ("List the operator's available clips, optionally for one recording.", ["sessionId", "page"], [], []),
            ["create_clip"] = ("Request confirmation to create an exact clip of a visible recording. Offsets are milliseconds.", ["sessionId", "title", "startMs", "endMs"], ["sessionId", "startMs", "endMs"], [PermissionIds.CREATE_CLIPS]),
            ["create_report"] = ("Request confirmation to generate an operations report over operating dates in the configured time zone.", ["roomIds", "startDate", "endDate", "uid"], ["roomIds", "startDate", "endDate"], [PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.GENERATE_ANALYTICS]),
            ["create_analysis"] = ("Request confirmation to run AI analysis on a completed recording.", ["sessionId"], ["sessionId"], [PermissionIds.VIEW_ANALYTICS, PermissionIds.GENERATE_ANALYTICS]),
            ["create_highlights"] = ("Request confirmation to generate AI live markers for a completed recording.", ["sessionId"], ["sessionId"], [PermissionIds.GENERATE_LIVE_MARKERS])
        };

    internal static bool IsWrite(string name) => name is "create_clip" or "create_report" or "create_analysis" or "create_highlights";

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
                    "roomIds" => new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                    "startMs" or "endMs" => new JsonObject { ["type"] = "number", ["minimum"] = 0 },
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
