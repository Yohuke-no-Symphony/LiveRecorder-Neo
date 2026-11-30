using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

internal sealed class AiAudienceSectionTools(AiAudiencePreferencesInput input, AiAnalysisMemory memory)
{
    private const string READ_EVIDENCE = "read_audience_evidence";
    private const string READ_STATE = "get_audience_section_state";
    private const string SUBMIT_FINDING = "submit_audience_finding";
    private const string FINISH_SECTION = "finish_audience_section";
    private const int MAX_FINISH_LIMITATIONS = 2;

    private readonly AiAudienceSectionMemory state = memory.AudienceSection!;

    internal AiAudiencePreferencesResult? Result { get; private set; }

    internal JsonArray Describe() => JsonNode.Parse($$$$"""
        [
          {"type":"function","function":{"name":"{{{{READ_EVIDENCE}}}}","description":"Read the next bounded page of evidence. Pass a returned cursor, omit it to continue, or pass an earlier cursor to review.",
            "parameters":{"type":"object","properties":{"cursor":{"type":"integer","minimum":0}},"additionalProperties":false}}},
          {"type":"function","function":{"name":"{{{{READ_STATE}}}}","description":"Recover the evidence cursor and one saved finding. Omit cursor to start at the first finding.",
            "parameters":{"type":"object","properties":{"cursor":{"type":"integer","minimum":0}},"additionalProperties":false}}},
          {"type":"function","function":{"name":"{{{{SUBMIT_FINDING}}}}","description":"Save one distinct finding in the assigned section using evidence already received.",
            "parameters":{"type":"object","properties":{"summary":{"type":"string","minLength":1,"maxLength":{{{{state.SubmissionLength}}}} },
              "evidenceIds":{"type":"array","minItems":1,"maxItems":{{{{AiAudiencePreferencesValidation.MAX_REFERENCES}}}},"uniqueItems":true,"items":{"type":"string"}}},
              "required":["summary","evidenceIds"],"additionalProperties":false}}},
          {"type":"function","function":{"name":"{{{{FINISH_SECTION}}}}","description":"After receiving all evidence, finish with a short overview and concrete limitations. Always include a limitation when no finding could be supported.",
            "parameters":{"type":"object","properties":{"overview":{"type":"string","minLength":1,"maxLength":{{{{state.SubmissionLength}}}} },
              "limitations":{"type":"array","maxItems":{{{{MAX_FINISH_LIMITATIONS}}}},"items":{"type":"string","minLength":1,"maxLength":{{{{state.SubmissionLength}}}} }}},
              "required":["overview","limitations"],"additionalProperties":false}}}
        ]
        """)!.AsArray();

    internal JsonNode Execute(string name, JsonObject arguments) => name switch
    {
        READ_EVIDENCE => ReadEvidence(arguments),
        READ_STATE => ReadState(arguments),
        SUBMIT_FINDING => SubmitFinding(arguments),
        FINISH_SECTION => Finish(arguments),
        _ => throw new AiToolValidationException("function.name", "Use one of the functions supplied for this section.")
    };

    private JsonNode ReadEvidence(JsonObject arguments)
    {
        var start = Cursor(arguments, state.EvidenceReadCount, state.EvidenceReadCount);
        var items = input.Evidence.Skip(start).Take(state.EvidencePageSize).ToArray();
        var end = start + items.Length;
        if (end > state.EvidenceReadCount)
        {
            state.EvidenceCountBeforePendingPage = state.EvidenceReadCount;
            state.EvidenceReadCount = end;
        }
        return JsonSerializer.SerializeToNode(new { items, nextCursor = end < input.Evidence.Count ? (int?)end : null }, AiAnalysisContexts.JsonOptions)!;
    }

    private JsonNode ReadState(JsonObject arguments)
    {
        var offset = Cursor(arguments, 0, state.Findings.Count);
        if (offset < state.Findings.Count)
        {
            var key = offset.ToString(CultureInfo.InvariantCulture);
            if (!memory.StateReadCursors.Contains(key, StringComparer.Ordinal))
            {
                memory.StateReadCursors.Add(key);
            }
        }
        return JsonSerializer.SerializeToNode(new
        {
            finding = state.Findings.ElementAtOrDefault(offset),
            nextCursor = offset + 1 < state.Findings.Count ? (int?)(offset + 1) : null,
            nextEvidenceCursor = state.EvidenceReadCount < input.Evidence.Count ? (int?)state.EvidenceReadCount : null,
            savedFindings = state.Findings.Count
        }, AiAnalysisContexts.JsonOptions)!;
    }

    private JsonNode SubmitFinding(JsonObject arguments)
    {
        var finding = new AiAudiencePreferenceFinding
        {
            Category = input.Section!,
            Summary = ReadText(arguments["summary"], "summary", state.SubmissionLength),
            EvidenceIds = ReadStrings(arguments["evidenceIds"], "evidenceIds", 1, AiAudiencePreferencesValidation.MAX_REFERENCES, 12)
        };
        if (arguments.Count != 2 || !AiAudiencePreferencesValidation.IsValidFinding(finding, input.Section!, input.Evidence.Take(state.EvidenceReadCount)))
        {
            throw new AiToolValidationException("evidenceIds", "Cite only evidence already delivered to this section. A topic must cite an ordinary chat sample.");
        }
        if (state.Findings.Any(item => item.Summary == finding.Summary &&
                item.EvidenceIds.ToHashSet(StringComparer.Ordinal).SetEquals(finding.EvidenceIds)))
        {
            return new JsonObject { ["savedFindings"] = state.Findings.Count, ["duplicate"] = true };
        }
        if (state.Findings.Count >= AiAudiencePreferencesValidation.MAX_FINDINGS)
        {
            throw new AiToolValidationException("summary", "The section already has its maximum number of findings. Finish the section after checking its evidence.");
        }
        state.Findings.Add(finding);
        return new JsonObject { ["savedFindings"] = state.Findings.Count };
    }

    private JsonNode Finish(JsonObject arguments)
    {
        if (state.EvidenceReadCount < input.Evidence.Count)
        {
            throw new AiToolValidationException("overview", "Read the remaining evidence before finishing the section.");
        }
        var result = new AiAudiencePreferencesResult
        {
            Overview = ReadText(arguments["overview"], "overview", state.SubmissionLength),
            Limitations = ReadStrings(arguments["limitations"], "limitations", 0, MAX_FINISH_LIMITATIONS, state.SubmissionLength),
            Findings = state.Findings.ToArray()
        };
        if (arguments.Count != 2 || !AiAudiencePreferencesValidation.IsValid(result, input))
        {
            throw new AiToolValidationException("limitations", "Submit an overview and concrete limitations. A section without findings requires at least one limitation.");
        }
        Result = result;
        return new JsonObject { ["sectionComplete"] = true };
    }

    private static int Cursor(JsonObject arguments, int fallback, int maximum)
    {
        if (arguments.Count == 0)
        {
            return fallback;
        }
        if (arguments.Count == 1 && arguments["cursor"] is JsonValue value && value.TryGetValue<int>(out var cursor) && cursor >= 0 && cursor <= maximum)
        {
            return cursor;
        }
        throw new AiToolValidationException("cursor", "Use a reachable cursor or omit it.");
    }

    private static string ReadText(JsonNode? node, string field, int maximum)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) && text.Length <= maximum)
        {
            return text.Trim();
        }
        throw new AiToolValidationException(field, $"Use nonempty text of at most {maximum} characters.");
    }

    private static string[] ReadStrings(JsonNode? node, string field, int minimum, int maximum, int length)
    {
        if (node is not JsonArray items || items.Count < minimum || items.Count > maximum)
        {
            throw new AiToolValidationException(field, $"Submit an array with {minimum} to {maximum} items.");
        }
        return items.Select(item => ReadText(item, field, length)).ToArray();
    }
}
