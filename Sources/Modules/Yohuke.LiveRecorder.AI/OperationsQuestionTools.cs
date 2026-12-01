using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

internal sealed class OperationsQuestionTools(AiAudiencePreferencesInput evidence, AiAnalysisMemory memory,
    Func<OperationsQuestionAnalyticsQuery, CancellationToken, Task<OperationsQuestionToolPage>> readStatistics,
    Func<AiAudienceArchiveQuery, CancellationToken, Task<AiAudienceArchivePage>> readArchive,
    Func<AiSessionInspectionQuery, CancellationToken, Task<AiSessionInspectionPage>> inspectSession)
{
    internal const string PREPARE_ANSWER = "prepare_operations_answer";
    internal const string CLARIFY = "request_clarification";
    private const string READ_REPORT = "read_report_analytics";
    private const int MAX_EVIDENCE_CHARACTERS = 512 * 1024;
    private static readonly JsonSerializerOptions QueryJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly AiAudienceSectionTools archives = new(evidence, memory, readArchive, inspectSession);
    private readonly OperationsQuestionMemory state = memory.OperationsQuestion!;

    internal JsonArray Describe()
    {
        var definitions = JsonNode.Parse("""
            [
              {"type":"function","function":{"name":"read_report_analytics","description":"Read one bounded dataset of the current report, using stable room references. Summary, rooms and days describe the snapshot. multiRoomShares applies filters to the complete cohort. userActivity is for the fixed individual only.",
                "parameters":{"type":"object","properties":{
                  "dataSet":{"type":"string","enum":["summary","rooms","days","combinations","multiRoomShares","userActivity"]},
                  "room":{"type":"string"},"fromDate":{"type":"string"},"toDate":{"type":"string"},"page":{"type":"integer","minimum":1},
                  "requiredRooms":{"type":"array","items":{"type":"string"},"uniqueItems":true},
                  "minRooms":{"type":"integer","minimum":2},"maxRooms":{"type":"integer","minimum":2},
                  "minRevenue":{"type":"number","minimum":0},"minInteractions":{"type":"integer","minimum":0}},
                  "additionalProperties":false,"required":["dataSet"]}}},
              {"type":"function","function":{"name":"prepare_operations_answer","description":"Finish evidence collection and select the evidence IDs directly supporting the final response. Use an empty list only when no evidence can support the answer.",
                "parameters":{"type":"object","properties":{"evidenceIds":{"type":"array","items":{"type":"string"},"uniqueItems":true,"maxItems":16}},
                  "required":["evidenceIds"],"additionalProperties":false}}},
              {"type":"function","function":{"name":"request_clarification","description":"Ask the operator a focused question when a missing condition or ambiguous room materially affects the analysis.",
                "parameters":{"type":"object","properties":{"question":{"type":"string","minLength":1,"maxLength":1200},
                  "options":{"type":"array","maxItems":3,"uniqueItems":true,"items":{"type":"string","maxLength":200}}},
                  "required":["question"],"additionalProperties":false}}}
            ]
            """)!.AsArray();
        foreach (var tool in archives.Describe())
        {
            if (tool is JsonObject definition && definition["function"]?["name"]?.GetValue<string>() is "read_audience_evidence" or "list_audience_archives" or
                "read_audience_archive" or AiAudienceInspectionTools.FIND_HOTSPOTS)
            {
                definitions.Add(definition.DeepClone());
            }
        }
        return definitions;
    }

    internal async Task<JsonNode> ReadAsync(string name, JsonObject arguments, CancellationToken cancellationToken)
    {
        if (name == READ_REPORT)
        {
            var query = arguments.Deserialize<OperationsQuestionAnalyticsQuery>(QueryJson)
                ?? throw new JsonException("Missing report query.");
            var page = await readStatistics(query, cancellationToken);
            if (page.Error is null && page.Evidence is { } item)
            {
                Remember(item);
            }
            return JsonSerializer.SerializeToNode(new
            {
                page.Data, EvidenceId = page.Evidence?.Id, page.NextPage, page.Error
            }, AiAnalysisContexts.JsonOptions)!;
        }
        if (name is not ("read_audience_evidence" or "list_audience_archives" or "read_audience_archive" or AiAudienceInspectionTools.FIND_HOTSPOTS))
        {
            throw new AiToolValidationException("function.name", "Choose a read-only tool from the supplied list.");
        }
        var response = await archives.ExecuteAsync(name, arguments, cancellationToken);
        archives.ConfirmArchiveDelivery();
        if (name is "read_audience_evidence" or "read_audience_archive" && response["items"] is JsonArray items)
        {
            foreach (var item in items)
            {
                if (item?.Deserialize<AiAudienceEvidence>(AiAnalysisContexts.JsonOptions) is { Id.Length: > 0 } delivered)
                {
                    Remember(delivered);
                }
            }
        }
        if (response["evidenceId"] is JsonValue id && id.TryGetValue<string>(out var evidenceId))
        {
            Remember(new() { Id = evidenceId, Kind = "Metrics", Text = response.ToJsonString(AiAnalysisContexts.JsonOptions) });
        }
        return response;
    }

    private void Remember(AiAudienceEvidence item)
    {
        if (state.Evidence.All(previous => previous.Id != item.Id))
        {
            state.Evidence.Add(item);
        }
        var characters = state.Evidence.Sum(value => value.Text.Length);
        while (characters > MAX_EVIDENCE_CHARACTERS && state.Evidence.Count > 1)
        {
            characters -= state.Evidence[0].Text.Length;
            state.Evidence.RemoveAt(0);
        }
    }
}
