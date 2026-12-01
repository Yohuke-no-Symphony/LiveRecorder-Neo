using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

internal sealed class AiAudienceSectionTools(AiAudiencePreferencesInput input, AiAnalysisMemory memory,
    Func<AiAudienceArchiveQuery, CancellationToken, Task<AiAudienceArchivePage>>? archiveReader,
    Func<AiSessionInspectionQuery, CancellationToken, Task<AiSessionInspectionPage>>? inspectionReader)
{
    private const string READ_EVIDENCE = "read_audience_evidence";
    private const string READ_STATE = "get_audience_section_state";
    private const string SUBMIT_FINDING = "submit_audience_finding";
    private const string FINISH_SECTION = "finish_audience_section";
    private const string LIST_ARCHIVES = "list_audience_archives";
    private const string READ_ARCHIVE = "read_audience_archive";
    internal const string ARCHIVE_CONTEXT_LIMIT = "AI_CONTEXT_LENGTH_EXCEEDED";
    private const int ARCHIVE_LIST_PAGE_SIZE = 4;
    private const int INSPECTION_ARCHIVE_DEFAULT_PAGE_SIZE = 16;
    private const int MAX_FINISH_LIMITATIONS = 2;

    private readonly AiAudienceSectionMemory state = memory.AudienceSection!;
    private readonly AiAudienceInspectionTools? inspection = input.InspectionEnabled && input.ArchiveSources is not null
        ? new(input, memory.AudienceSection!, inspectionReader) : null;

    internal AiAudiencePreferencesResult? Result { get; private set; }
    internal bool AdvancedPage { get; private set; }
    private int MaximumArchivePageSize => input.InspectionEnabled ? AiAudienceArchiveQuery.MAXIMUM_PAGE_SIZE
        : AiAudienceArchiveQuery.LEGACY_MAXIMUM_PAGE_SIZE;

    internal JsonArray Describe()
    {
        var finishDescription = input.ArchiveSources is null
            ? "After receiving all evidence, finish with a short overview and concrete limitations. Always include a limitation when no finding could be supported."
            : "After receiving all statistics, finish with a short overview and concrete limitations. Archive browsing is optional. Always include a limitation when no finding could be supported.";
        var definitions = JsonNode.Parse($$$$"""
        [
          {"type":"function","function":{"name":"{{{{READ_EVIDENCE}}}}","description":"Read the next bounded page of evidence. Pass a returned cursor, omit it to continue, or pass an earlier cursor to review.",
            "parameters":{"type":"object","properties":{"cursor":{"type":"integer","minimum":0}},"additionalProperties":false}}},
          {"type":"function","function":{"name":"{{{{READ_STATE}}}}","description":"Recover the evidence cursor and one saved finding. Omit cursor to start at the first finding.",
            "parameters":{"type":"object","properties":{"cursor":{"type":"integer","minimum":0}},"additionalProperties":false}}},
          {"type":"function","function":{"name":"{{{{SUBMIT_FINDING}}}}","description":"Save one distinct finding in the assigned section using evidence already received.",
            "parameters":{"type":"object","properties":{"summary":{"type":"string","minLength":1,"maxLength":{{{{state.SubmissionLength}}}} },
              "evidenceIds":{"type":"array","minItems":1,"maxItems":{{{{AiAudiencePreferencesValidation.MAX_REFERENCES}}}},"uniqueItems":true,"items":{"type":"string"}}},
              "required":["summary","evidenceIds"],"additionalProperties":false}}},
          {"type":"function","function":{"name":"{{{{FINISH_SECTION}}}}","description":"{{{{finishDescription}}}}",
            "parameters":{"type":"object","properties":{"overview":{"type":"string","minLength":1,"maxLength":{{{{state.SubmissionLength}}}} },
              "limitations":{"type":"array","maxItems":{{{{MAX_FINISH_LIMITATIONS}}}},"items":{"type":"string","minLength":1,"maxLength":{{{{state.SubmissionLength}}}} }}},
              "required":["overview","limitations"],"additionalProperties":false}}}
        ]
        """)!.AsArray();
        if (input.ArchiveSources is not null)
        {
            definitions.Add(JsonNode.Parse($$$$"""
                {"type":"function","function":{"name":"{{{{LIST_ARCHIVES}}}}","description":"List the report's archived sessions with source IDs and allowed time offsets. Pass nextCursor for the next page.",
                  "parameters":{"type":"object","properties":{"cursor":{"type":"integer","minimum":0}},"additionalProperties":false}}}
                """));
            definitions.Add(JsonNode.Parse($$$$"""
                {"type":"function","function":{"name":"{{{{READ_ARCHIVE}}}}","description":"Read original records in one chosen session and time window. The offsets are milliseconds since the session started. Pass nextCursor with the same filters to continue even if the page is empty.",
                  "parameters":{"type":"object","properties":{
                    "sourceId":{"type":"string","maxLength":{{{{AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH}}}}},
                    "kind":{"type":"string","enum":["Danmu","Translation","SuperChat","LiveMarker"]},
                    "fromMs":{"type":"number"},"toMs":{"type":"number"},
                    "search":{"type":"string","maxLength":{{{{AiAudienceArchiveQuery.MAXIMUM_SEARCH_LENGTH}}}}},
                    "cursor":{"type":"integer","minimum":0},
                    "limit":{"type":"integer","minimum":1,"maximum":{{{{MaximumArchivePageSize}}}}}
                  },"required":["sourceId","kind","fromMs","toMs"],"additionalProperties":false}}}
                """));
        }
        if (inspection is not null)
        {
            AiAudienceInspectionTools.AppendDefinitions(definitions);
        }
        return definitions;
    }

    internal async Task<JsonNode> ExecuteAsync(string name, JsonObject arguments, CancellationToken cancellationToken)
    {
        AdvancedPage = false;
        if (inspection is not null && name is (AiAudienceInspectionTools.FIND_HOTSPOTS or AiAudienceInspectionTools.GET_SESSION_METRICS))
        {
            var (response, advanced) = await inspection.ReadAsync(name, arguments, cancellationToken);
            AdvancedPage = advanced;
            return response;
        }
        return name switch
        {
            READ_EVIDENCE => ReadEvidence(arguments),
            READ_STATE => ReadState(arguments),
            SUBMIT_FINDING => SubmitFinding(arguments),
            FINISH_SECTION => Finish(arguments),
            LIST_ARCHIVES when input.ArchiveSources is { } sources => ListArchives(arguments, sources),
            READ_ARCHIVE when input.ArchiveSources is { } sources => await ReadArchiveAsync(arguments, sources, cancellationToken),
            _ => throw new AiToolValidationException("function.name", "Use one of the functions supplied for this section.")
        };
    }

    internal void ConfirmArchiveDelivery()
    {
        AdvancedPage = false;
        inspection?.ConfirmDelivery();
        if (state.PendingArchiveRead is not { } read)
        {
            return;
        }
        if (read.Page.Items.Count > 0)
        {
            var evidence = state.ArchiveEvidence ??= [];
            var existing = evidence.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            evidence.AddRange(read.Page.Items.Where(item => existing.Add(item.Id)));
        }
        (state.ArchiveReads ??= []).Add(read with { Page = read.Page with { Items = [] } });
        state.PendingArchiveRead = null;
    }

    internal static AiAudiencePreferencesInput WithDeliveredArchiveEvidence(AiAudiencePreferencesInput input, AiAudienceSectionMemory? state) =>
        input.ArchiveSources is not null && state?.ArchiveEvidence is { Count: > 0 } archive
            ? input with { Evidence = input.Evidence.Concat(archive).DistinctBy(item => item.Id, StringComparer.Ordinal).ToArray() }
            : input;

    internal static int RequiredEvidenceCount(AiAudiencePreferencesInput input) =>
        input.ArchiveSources is null ? input.Evidence.Count
            : input.Evidence.Select((item, index) => item.Kind == "Metrics" ? index + 1 : 0).DefaultIfEmpty().Max();

    internal static JsonNode ArchiveState(AiAudiencePreferencesInput input, AiAudienceSectionMemory state)
    {
        var last = state.ArchiveReads?.LastOrDefault();
        return JsonSerializer.SerializeToNode(new
        {
            sourceCount = input.ArchiveSources!.Count,
            deliveredEvidenceCount = state.ArchiveEvidence?.Count ?? 0,
            lastQuery = last?.Query,
            nextCursor = last?.Page.NextCursor,
            error = last?.Page.Error,
            retryQuery = state.ArchiveRetryQuery
        }, AiAnalysisContexts.JsonOptions)!;
    }

    private JsonNode ListArchives(JsonObject arguments, IReadOnlyList<AiAudienceArchiveSource> sources)
    {
        var start = Cursor(arguments, 0, sources.Count);
        var items = sources.Skip(start).Take(ARCHIVE_LIST_PAGE_SIZE).ToArray();
        var end = start + items.Length;
        var key = "archive-sources:" + start.ToString(CultureInfo.InvariantCulture);
        if (items.Length > 0 && !memory.StateReadCursors.Contains(key, StringComparer.Ordinal))
        {
            memory.StateReadCursors.Add(key);
        }
        return JsonSerializer.SerializeToNode(new { items, nextCursor = end < sources.Count ? (int?)end : null }, AiAnalysisContexts.JsonOptions)!;
    }

    private async Task<JsonNode> ReadArchiveAsync(JsonObject arguments, IReadOnlyList<AiAudienceArchiveSource> sources,
        CancellationToken cancellationToken)
    {
        var query = ParseArchiveQuery(arguments, sources);
        if (state.ArchiveReads?.Any(read => read.Page.Error == ARCHIVE_CONTEXT_LIMIT &&
                read.Query.Cursor == query.Cursor && SameWindow(read.Query, query)) == true)
        {
            return ArchiveResponse([], null, ARCHIVE_CONTEXT_LIMIT);
        }
        var previous = query.Cursor is null ? null : state.ArchiveReads?.LastOrDefault(read =>
            read.Page.NextCursor == query.Cursor && SameWindow(read.Query, query));
        if (query.Cursor.HasValue && previous is null)
        {
            throw new AiToolValidationException("cursor", "Reuse a nextCursor already delivered for the same source, category, window, and search.");
        }
        if (archiveReader is null)
        {
            return ArchiveResponse([], null, "AI_SOURCE_UNAVAILABLE");
        }

        var page = await archiveReader(query, cancellationToken);
        if (page.Error is { } error)
        {
            return ArchiveResponse([], null, error is "REQUEST_INVALID" or "AI_SOURCE_UNAVAILABLE" or "AI_CALL_LIMIT_REACHED"
                or "TRANSLATION_DANMU_PATTERN_TIMEOUT" or "TRANSLATION_DANMU_PATTERN_INVALID" ? error : "AI_SOURCE_UNAVAILABLE");
        }
        if (!IsValidPage(query, page) || previous is not null && previous.Page.Revision != page.Revision)
        {
            return ArchiveResponse([], null, "AI_SOURCE_UNAVAILABLE");
        }
        if (state.ArchiveReads?.Any(read => read.Query == query && read.Page.Error is null) != true)
        {
            var delivered = input.InspectionEnabled ? page with { Items = page.Items.Select(Metadata).ToArray() } : page;
            state.PendingArchiveRead = new(query, delivered);
            var ranges = state.ArchiveReads?.Where(read => read.Page.Error is null && SameWindow(read.Query, query) &&
                read.Page.Revision == page.Revision).Select(read => (read.Query.Cursor, read.Page.NextCursor));
            AdvancedPage = !input.InspectionEnabled || !Covers(ranges, query.Cursor, page.NextCursor);
        }
        state.ArchiveRetryQuery = null;
        return ArchiveResponse(page.Items, page.NextCursor);
    }

    private AiAudienceArchiveQuery ParseArchiveQuery(JsonObject arguments, IReadOnlyList<AiAudienceArchiveSource> sources)
    {
        if (arguments.Any(argument => argument.Key is not ("sourceId" or "kind" or "fromMs" or "toMs" or "search" or "cursor" or "limit")))
        {
            throw new AiToolValidationException("function.arguments", "Use only the supplied archive query fields.");
        }
        var sourceId = ReadText(arguments["sourceId"], "sourceId", AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH);
        var source = sources.FirstOrDefault(item => item.Id == sourceId)
            ?? throw new AiToolValidationException("sourceId", "Choose a source listed for this report.");
        var kind = ReadText(arguments["kind"], "kind", 16);
        if (!AiAudienceArchiveQuery.IsSupportedKind(kind))
        {
            throw new AiToolValidationException("kind", "Use Danmu, Translation, SuperChat, or LiveMarker.");
        }
        if (arguments["fromMs"] is not JsonValue from || !from.TryGetValue<double>(out var fromMs) || !double.IsFinite(fromMs) ||
            arguments["toMs"] is not JsonValue to || !to.TryGetValue<double>(out var toMs) || !double.IsFinite(toMs) ||
            fromMs < source.FromMs || toMs > source.ToMs || fromMs >= toMs || toMs - fromMs > AiAudienceArchiveQuery.MAXIMUM_WINDOW_MS)
        {
            throw new AiToolValidationException("fromMs", "Choose a window of at most 30 minutes within the source's listed offsets.");
        }
        string? search = null;
        if (arguments["search"] is { } searchNode)
        {
            if (searchNode is not JsonValue value || !value.TryGetValue<string>(out var text) ||
                text.Length > AiAudienceArchiveQuery.MAXIMUM_SEARCH_LENGTH)
            {
                throw new AiToolValidationException("search", $"Use up to {AiAudienceArchiveQuery.MAXIMUM_SEARCH_LENGTH} characters.");
            }
            search = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        var cursor = ReadOptionalInteger(arguments["cursor"], "cursor", 0, int.MaxValue);
        var query = new AiAudienceArchiveQuery
        {
            SourceId = sourceId, Kind = kind, FromMs = fromMs, ToMs = toMs, Search = search, Cursor = cursor == 0 ? null : cursor
        };
        var limit = ReadOptionalInteger(arguments["limit"], "limit", 1, MaximumArchivePageSize) ??
            (input.InspectionEnabled ? INSPECTION_ARCHIVE_DEFAULT_PAGE_SIZE : query.Limit);
        if (state.ArchiveRetryQuery is { } retry && SameWindow(retry, query) && retry.Cursor == query.Cursor)
        {
            limit = Math.Min(limit, retry.Limit);
        }
        return query with { Limit = limit };
    }

    private bool IsValidPage(AiAudienceArchiveQuery query, AiAudienceArchivePage page)
    {
        if (page.Items.Count > query.Limit || page.NextCursor is { } next && next <= (query.Cursor ?? 0) ||
            input.InspectionEnabled && string.IsNullOrEmpty(page.Revision))
        {
            return false;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        return page.Items.All(item => item.Kind == query.Kind && item.SourceId == query.SourceId &&
            item.OffsetMs >= query.FromMs && item.OffsetMs < query.ToMs &&
            !string.IsNullOrWhiteSpace(item.Id) && item.Id.Length <= AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH &&
            ids.Add(item.Id) && !input.Evidence.Any(existing => existing.Id == item.Id && existing != item) &&
            state.ArchiveEvidence?.Any(existing => existing.Id == item.Id &&
                existing != (input.InspectionEnabled ? Metadata(item) : item)) != true);
    }

    internal static AiAudienceEvidence Metadata(AiAudienceEvidence evidence) => evidence with { Text = "" };

    internal static bool Covers(IEnumerable<(int? Cursor, int? NextCursor)>? ranges, int? cursor, int? nextCursor)
    {
        var coveredThrough = cursor ?? 0;
        foreach (var range in (ranges ?? []).OrderBy(range => range.Cursor ?? 0))
        {
            if ((range.Cursor ?? 0) > coveredThrough)
            {
                return false;
            }
            if (range.NextCursor is null)
            {
                return true;
            }
            coveredThrough = Math.Max(coveredThrough, range.NextCursor.Value);
            if (nextCursor <= coveredThrough)
            {
                return true;
            }
        }
        return false;
    }

    private static bool SameWindow(AiAudienceArchiveQuery left, AiAudienceArchiveQuery right) =>
        left.SourceId == right.SourceId && left.Kind == right.Kind && left.FromMs == right.FromMs && left.ToMs == right.ToMs && left.Search == right.Search;

    private static JsonNode ArchiveResponse(IReadOnlyList<AiAudienceEvidence> items, int? nextCursor, string? error = null) =>
        JsonSerializer.SerializeToNode(new { items, nextCursor, error }, AiAnalysisContexts.JsonOptions)!;

    internal static int? ReadOptionalInteger(JsonNode? node, string field, int minimum, int maximum)
    {
        if (node is null)
        {
            return null;
        }
        if (node is JsonValue value && value.TryGetValue<int>(out var number) && number >= minimum && number <= maximum)
        {
            return number;
        }
        throw new AiToolValidationException(field, $"Use an integer between {minimum} and {maximum}.");
    }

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
        var response = JsonSerializer.SerializeToNode(new
        {
            finding = state.Findings.ElementAtOrDefault(offset),
            nextCursor = offset + 1 < state.Findings.Count ? (int?)(offset + 1) : null,
            nextEvidenceCursor = state.EvidenceReadCount < input.Evidence.Count ? (int?)state.EvidenceReadCount : null,
            savedFindings = state.Findings.Count
        }, AiAnalysisContexts.JsonOptions)!.AsObject();
        if (input.ArchiveSources is not null)
        {
            response["archive"] = ArchiveState(input, state);
        }
        if (inspection is not null)
        {
            response["sessionInspection"] = AiAudienceInspectionTools.State(state);
        }
        return response;
    }

    private JsonNode SubmitFinding(JsonObject arguments)
    {
        var idLength = input.ArchiveSources is null ? AiAudiencePreferencesValidation.LEGACY_EVIDENCE_ID_LENGTH
            : AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH;
        var finding = new AiAudiencePreferenceFinding
        {
            Category = input.Section!,
            Summary = ReadText(arguments["summary"], "summary", state.SubmissionLength),
            EvidenceIds = ReadStrings(arguments["evidenceIds"], "evidenceIds", 1, AiAudiencePreferencesValidation.MAX_REFERENCES, idLength)
        };
        var delivered = input.Evidence.Take(state.EvidenceReadCount);
        if (input.ArchiveSources is not null && state.ArchiveEvidence is { } archive)
        {
            delivered = delivered.Concat(archive).DistinctBy(item => item.Id, StringComparer.Ordinal);
        }
        if (arguments.Count != 2 || !AiAudiencePreferencesValidation.IsValidFinding(finding, input.Section!, delivered, input.ArchiveSources is not null))
        {
            throw new AiToolValidationException("evidenceIds", input.ArchiveSources is null
                ? "Cite only evidence already delivered to this section. A topic must cite an ordinary chat sample."
                : "Cite only evidence already delivered to this section. A topic must cite Danmu or SuperChat. Translation and LiveMarker may provide context.");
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
        if (state.EvidenceReadCount < RequiredEvidenceCount(input))
        {
            throw new AiToolValidationException("overview", input.ArchiveSources is null
                ? "Read the remaining evidence before finishing the section."
                : "Read the remaining statistics before finishing the section.");
        }
        var result = new AiAudiencePreferencesResult
        {
            Overview = ReadText(arguments["overview"], "overview", state.SubmissionLength),
            Limitations = ReadStrings(arguments["limitations"], "limitations", 0, MAX_FINISH_LIMITATIONS, state.SubmissionLength),
            Findings = state.Findings.ToArray()
        };
        if (arguments.Count != 2 || !AiAudiencePreferencesValidation.IsValid(result, WithDeliveredArchiveEvidence(input, state)))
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

    internal static string ReadText(JsonNode? node, string field, int maximum)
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
