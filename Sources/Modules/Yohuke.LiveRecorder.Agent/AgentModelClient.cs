using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Agent;

internal sealed class AgentModelClient(HttpClient http, AiSettings settings, string key)
{
    internal async Task<JsonObject> CompleteAsync(JsonArray messages, JsonArray tools, Func<string, Task> append, CancellationToken ct,
        Action<int?, int?>? onUsage = null, bool disableDefaultThinking = false)
    {
        var requestSettings = settings;
        if (disableDefaultThinking && settings is { Provider: "DeepSeek", ThinkingMode: "Default", ReasoningEffort: "Default" })
        {
            requestSettings = settings.Copy();
            requestSettings.ThinkingMode = "Disabled";
        }
        var payload = AiChatCompletionProtocol.CreatePayload(requestSettings, messages, requestSettings.MaxOutputTokens, true);
        if (onUsage is not null)
        {
            payload["stream_options"] = new JsonObject { ["include_usage"] = true };
        }
        if (tools.Count > 0)
        {
            payload["tools"] = tools.DeepClone();
            payload["tool_choice"] = "auto";
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, AiAnalysisPolicy.Endpoint(settings.BaseUrl)) { Content = JsonContent.Create(payload) };
        request.Headers.Accept.Add(new("text/event-stream"));
        if (key.Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = settings.RequestTimeoutSeconds == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(Math.Min(4294967, settings.RequestTimeoutSeconds));
        timeout.CancelAfter(delay);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                throw new HttpRequestException($"AI_HTTP_{(int)response.StatusCode}", null, response.StatusCode);
            }
            var bytes = new byte[8192];
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            var size = await body.ReadAsync(bytes, timeout.Token);
            var error = Encoding.UTF8.GetString(bytes, 0, size);
            if ((int)response.StatusCode is 400 or 413 or 422 && (error.Contains("context_length", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("context window", StringComparison.OrdinalIgnoreCase) || error.Contains("maximum context", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("input_too_long", StringComparison.OrdinalIgnoreCase)))
            {
                throw new AgentContextLengthException();
            }
            throw new HttpRequestException("AI HTTP " + (int)response.StatusCode, null, response.StatusCode);
        }
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token);
            var json = await response.Content.ReadFromJsonAsync<JsonObject>(timeout.Token);
            if (json?["usage"] is JsonObject usage)
            {
                onUsage?.Invoke(Count(usage["prompt_tokens"]), Count(usage["completion_tokens"]));
            }
            var choice = json?["choices"] is JsonArray { Count: > 0 } records ? records[0] : null;
            var reason = choice?["finish_reason"]?.ToString();
            var message = choice?["message"] as JsonObject;
            if (reason == "content_filter" || message is null && reason != "length")
            {
                throw new InvalidDataException("The model returned an incomplete answer.");
            }
            var text = Text(message?["content"]);
            if (text.Length > 0)
            {
                await append(text);
            }
            if (reason == "length")
            {
                throw new AgentOutputLimitException(message?["tool_calls"] is JsonArray { Count: > 0 },
                    message?["reasoning_content"]?.ToString() is { Length: > 0 });
            }
            message!["content"] = text;
            ValidateCalls(message["tool_calls"]);
            return message.DeepClone().AsObject();
        }
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        var textBody = new StringBuilder();
        var reasoning = new StringBuilder();
        var calls = new SortedDictionary<int, JsonObject>();
        var frame = new StringBuilder();
        string? finish = null;
        int? promptUsage = null;
        int? completionUsage = null;
        long total = 0;
        while (true)
        {
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null && frame.Length == 0)
            {
                break;
            }
            line ??= "";
            timeout.CancelAfter(delay);
            total += line.Length;
            if (total > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("Model stream size exceeded.");
            }
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                frame.AppendLine(line[5..].TrimStart());
                continue;
            }
            if (line.Length != 0 || frame.Length == 0)
            {
                continue;
            }
            var raw = frame.ToString().Trim();
            frame.Clear();
            if (raw == "[DONE]")
            {
                break;
            }
            var json = JsonNode.Parse(raw);
            if (json?["usage"] is JsonObject usage)
            {
                promptUsage = Count(usage["prompt_tokens"]) ?? promptUsage;
                completionUsage = Count(usage["completion_tokens"]) ?? completionUsage;
            }
            if (json?["error"] is not null)
            {
                throw new InvalidDataException("The model stream reported an error.");
            }
            if (json?["choices"] is not JsonArray { Count: > 0 } choices)
            {
                continue;
            }
            var choice = choices[0];
            finish = choice?["finish_reason"]?.ToString() ?? finish;
            var delta = choice?["delta"];
            if (Text(delta?["content"]) is { Length: > 0 } piece)
            {
                textBody.Append(piece);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                await append(piece);
                timeout.CancelAfter(delay);
            }
            reasoning.Append(delta?["reasoning_content"]?.ToString());
            if (delta?["tool_calls"] is not JsonArray fragments)
            {
                continue;
            }
            foreach (var part in fragments)
            {
                var index = part?["index"]?.GetValue<int>() ?? 0;
                if (!calls.TryGetValue(index, out var call))
                {
                    call = new()
                    {
                        ["id"] = "",
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = "", ["arguments"] = "" }
                    };
                    calls.Add(index, call);
                }
                if (part?["id"] is { } callId)
                {
                    call["id"] = call["id"]!.ToString() + callId;
                }
                var fn = call["function"]!;
                fn["name"] = fn["name"]!.ToString() + part?["function"]?["name"];
                fn["arguments"] = fn["arguments"]!.ToString() + part?["function"]?["arguments"];
            }
        }
        onUsage?.Invoke(promptUsage, completionUsage);
        if (finish == "length")
        {
            throw new AgentOutputLimitException(calls.Count > 0, reasoning.Length > 0);
        }
        if (finish is not ("stop" or "tool_calls"))
        {
            throw new InvalidDataException("AI_RESPONSE_INTERRUPTED");
        }
        var result = new JsonObject { ["role"] = "assistant", ["content"] = textBody.ToString() };
        if (calls.Count > 0)
        {
            result["tool_calls"] = new JsonArray(calls.Values.Cast<JsonNode>().ToArray());
        }
        if (reasoning.Length > 0 && settings.Provider == "DeepSeek")
        {
            result["reasoning_content"] = reasoning.ToString();
        }
        ValidateCalls(result["tool_calls"]);
        return result;
    }

    private static int? Count(JsonNode? count) => count is JsonValue number && number.TryGetValue<int>(out var value) && value >= 0 ? value : null;

    private static string Text(JsonNode? content) => content switch
    {
        null => "",
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonArray blocks => string.Concat(blocks.Where(b => b?["type"]?.ToString() == "text").Select(b => b!["text"]?.ToString())),
        _ => throw new InvalidDataException("Unsupported model message content.")
    };

    private static void ValidateCalls(JsonNode? node)
    {
        if (node is not JsonArray calls)
        {
            return;
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (call?["id"]?.ToString() is not { Length: > 0 } id || !ids.Add(id) ||
                string.IsNullOrWhiteSpace(call["function"]?["name"]?.ToString()))
            {
                throw new InvalidDataException("The model returned an incomplete tool call.");
            }
        }
    }
}
