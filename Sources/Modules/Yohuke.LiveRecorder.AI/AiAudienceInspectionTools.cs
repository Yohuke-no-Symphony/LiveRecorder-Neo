using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

internal sealed class AiAudienceInspectionTools(AiAudiencePreferencesInput input, AiAudienceSectionMemory state,
    Func<AiSessionInspectionQuery, CancellationToken, Task<AiSessionInspectionPage>>? reader)
{
    internal const string FIND_HOTSPOTS = "find_hotspots";
    internal const string GET_SESSION_METRICS = "get_session_metrics";

    internal static void AppendDefinitions(JsonArray definitions)
    {
        definitions.Add(JsonNode.Parse($$$$"""
            {"type":"function","function":{"name":"{{{{FIND_HOTSPOTS}}}}","description":"Find archived discussion windows ranked by unique ordinary chatters and message counts. Set baseline to true for comparison windows. Omit sourceId to consider the report's full scope. Reuse nextCursor with the same filters.",
              "parameters":{"type":"object","properties":{"sourceId":{"type":"string","maxLength":32},
                "baseline":{"type":"boolean"},"cursor":{"type":"integer","minimum":0},
                "limit":{"type":"integer","minimum":1,"maximum":{{{{AiSessionInspectionQuery.MAXIMUM_PAGE_SIZE}}}}}},"additionalProperties":false}}}
            """));
        definitions.Add(JsonNode.Parse($$$$"""
            {"type":"function","function":{"name":"{{{{GET_SESSION_METRICS}}}}","description":"Read minute statistics for a listed archive in recording-relative milliseconds. Supply both bounds to select a window or omit both for the allowed range. These are room-wide figures. Reuse nextCursor with the same filters.",
              "parameters":{"type":"object","properties":{"sourceId":{"type":"string","maxLength":32},"fromMs":{"type":"number"},
                "toMs":{"type":"number"},"cursor":{"type":"integer","minimum":0},
                "limit":{"type":"integer","minimum":1,"maximum":{{{{AiSessionInspectionQuery.MAXIMUM_PAGE_SIZE}}}}}},"required":["sourceId"],"additionalProperties":false}}}
            """));
    }

    internal async Task<(JsonNode Response, bool Advanced)> ReadAsync(string name, JsonObject arguments, CancellationToken cancellationToken)
    {
        var query = ParseQuery(name, arguments);
        if (state.InspectionReads?.Any(read => read.Error == AiAudienceSectionTools.ARCHIVE_CONTEXT_LIMIT &&
                read.Query.Cursor == query.Cursor && SameScope(read.Query, query)) == true)
        {
            return (Error(AiAudienceSectionTools.ARCHIVE_CONTEXT_LIMIT), false);
        }
        var previous = query.Cursor is null ? null : state.InspectionReads?.LastOrDefault(read =>
            read.Error is null && read.NextCursor == query.Cursor && SameScope(read.Query, query));
        if (query.Cursor.HasValue && previous is null)
        {
            throw new AiToolValidationException("cursor", "Reuse a nextCursor already delivered for the same tool and filters.");
        }
        if (reader is null)
        {
            return (Error("AI_SOURCE_UNAVAILABLE"), false);
        }

        var page = await reader(query, cancellationToken);
        if (page.Error is { } error)
        {
            return (Error(error is "REQUEST_INVALID" or "AI_CALL_LIMIT_REACHED" or AiSessionInspectionPage.METRICS_FORBIDDEN
                ? error : "AI_SOURCE_UNAVAILABLE"), false);
        }
        if (!IsValidPage(query, page) || previous is not null && previous.Revision != page.Revision)
        {
            return (Error("AI_SOURCE_UNAVAILABLE"), false);
        }

        var advanced = false;
        if (state.InspectionReads?.Any(read => read.Error is null && read.Query == query) != true)
        {
            state.PendingInspectionRead = new(query, page.NextCursor, page.Revision)
            {
                Evidence = page.Evidence is null ? null : AiAudienceSectionTools.Metadata(page.Evidence)
            };
            var ranges = state.InspectionReads?.Where(read => read.Error is null && SameScope(read.Query, query) &&
                read.Revision == page.Revision).Select(read => (read.Query.Cursor, read.NextCursor));
            advanced = !AiAudienceSectionTools.Covers(ranges, query.Cursor, page.NextCursor);
        }
        state.InspectionRetryQuery = null;
        return (JsonSerializer.SerializeToNode(new
        {
            page.SourceId, page.FromMs, page.ToMs, page.Windows, page.Buckets,
            page.SourceCount, page.AvailableSourceCount, page.NextCursor, EvidenceId = page.Evidence?.Id
        }, AiAnalysisContexts.JsonOptions)!, advanced);
    }

    internal void ConfirmDelivery()
    {
        if (state.PendingInspectionRead is not { } read)
        {
            return;
        }
        if (read.Evidence is { } item)
        {
            var evidence = state.ArchiveEvidence ??= [];
            if (!evidence.Any(existing => existing.Id == item.Id))
            {
                evidence.Add(item);
            }
        }
        (state.InspectionReads ??= []).Add(read with { Evidence = null });
        state.PendingInspectionRead = null;
    }

    internal static JsonNode State(AiAudienceSectionMemory state)
    {
        var last = state.InspectionReads?.LastOrDefault();
        return JsonSerializer.SerializeToNode(new
        {
            lastQuery = last?.Query, nextCursor = last?.NextCursor, error = last?.Error, retryQuery = state.InspectionRetryQuery
        }, AiAnalysisContexts.JsonOptions)!;
    }

    private AiSessionInspectionQuery ParseQuery(string name, JsonObject arguments)
    {
        var hotspots = name == FIND_HOTSPOTS;
        if (arguments.Any(argument => argument.Key is not ("sourceId" or "cursor" or "limit") &&
                (hotspots ? argument.Key != "baseline" : argument.Key is not ("fromMs" or "toMs"))))
        {
            throw new AiToolValidationException("function.arguments", "Use only the supplied fields for this tool.");
        }
        var sourceId = hotspots && arguments["sourceId"] is null ? null :
            AiAudienceSectionTools.ReadText(arguments["sourceId"], "sourceId", AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH);
        var source = sourceId is null ? null : (input.ArchiveSources!.FirstOrDefault(item => item.Id == sourceId)
            ?? throw new AiToolValidationException("sourceId", "Choose a source listed for this report."));
        var from = ReadOffset(arguments["fromMs"], "fromMs");
        var to = ReadOffset(arguments["toMs"], "toMs");
        if ((from.HasValue || to.HasValue) && (source is null || !from.HasValue || !to.HasValue ||
                from < source.FromMs || to > source.ToMs || from >= to))
        {
            throw new AiToolValidationException("fromMs", "Use both bounds within the listed time range for a single source.");
        }
        var baseline = false;
        if (arguments["baseline"] is { } value && (value is not JsonValue flag || !flag.TryGetValue(out baseline)))
        {
            throw new AiToolValidationException("baseline", "Use true or false.");
        }
        var cursor = AiAudienceSectionTools.ReadOptionalInteger(arguments["cursor"], "cursor", 0, int.MaxValue);
        var limit = AiAudienceSectionTools.ReadOptionalInteger(arguments["limit"], "limit", 1, AiSessionInspectionQuery.MAXIMUM_PAGE_SIZE)
            ?? AiSessionInspectionQuery.DEFAULT_PAGE_SIZE;
        var query = new AiSessionInspectionQuery
        {
            Kind = hotspots ? AiSessionInspectionQuery.HOTSPOTS : AiSessionInspectionQuery.METRICS,
            SourceId = sourceId, FromMs = from, ToMs = to, Baseline = baseline, Cursor = cursor == 0 ? null : cursor, Limit = limit
        };
        if (state.InspectionRetryQuery is { } retry && SameScope(retry, query) && retry.Cursor == query.Cursor)
        {
            query = query with { Limit = Math.Min(limit, retry.Limit ?? AiSessionInspectionQuery.DEFAULT_PAGE_SIZE) };
        }
        return query;
    }

    private bool IsValidPage(AiSessionInspectionQuery query, AiSessionInspectionPage page)
    {
        if (page.NextCursor is { } next && next <= (query.Cursor ?? 0) || page.SourceId != query.SourceId || string.IsNullOrEmpty(page.Revision) ||
            page.Windows.Count + page.Buckets.Count > (query.Limit ?? AiSessionInspectionQuery.DEFAULT_PAGE_SIZE))
        {
            return false;
        }
        if (page.Evidence is { } item)
        {
            var metadata = AiAudienceSectionTools.Metadata(item);
            if (item.Kind != "Metrics" || item.SourceId != page.SourceId || item.OffsetMs != page.FromMs ||
                string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH ||
                input.Evidence.Any(existing => existing.Id == item.Id) ||
                state.ArchiveEvidence?.Any(existing => existing.Id == item.Id && existing != metadata) == true)
            {
                return false;
            }
        }
        if (query.Kind == AiSessionInspectionQuery.HOTSPOTS)
        {
            return page.FromMs is null && page.ToMs is null && page.Buckets.Count == 0 &&
                page.Windows.All(window => window.PeakMs >= window.FromMs && window.PeakMs < window.ToMs &&
                    IsWithinSource(query, window.SourceId, window.FromMs, window.ToMs));
        }
        return page.Windows.Count == 0 && page.FromMs is { } from && page.ToMs is { } to &&
            IsWithinSource(query, query.SourceId!, from, to) &&
            page.Buckets.All(bucket => bucket.OffsetMs >= from && bucket.DurationMs > 0 && bucket.OffsetMs + bucket.DurationMs <= to);
    }

    private bool IsWithinSource(AiSessionInspectionQuery query, string sourceId, double from, double to)
    {
        var source = input.ArchiveSources!.FirstOrDefault(item => item.Id == sourceId);
        return source is not null && (query.SourceId is null || query.SourceId == sourceId) && double.IsFinite(from) && double.IsFinite(to) &&
            from >= (query.FromMs ?? source.FromMs) && to <= (query.ToMs ?? source.ToMs) && from < to;
    }

    private static double? ReadOffset(JsonNode? node, string field)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number))
        {
            return number;
        }
        throw new AiToolValidationException(field, "Use a finite recording-relative offset in milliseconds.");
    }

    private static bool SameScope(AiSessionInspectionQuery left, AiSessionInspectionQuery right) =>
        left.Kind == right.Kind && left.SourceId == right.SourceId && left.FromMs == right.FromMs &&
        left.ToMs == right.ToMs && left.Baseline == right.Baseline;

    private static JsonObject Error(string code) => new() { ["error"] = code };
}
