using System.Text;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.AI;

internal sealed class OpenAiTextStreamReader(long responseLimit)
{
    private const int MAX_ANSWER_LENGTH = 65536;

    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly StringBuilder answer = new();
    private readonly StringBuilder data = new();
    private string finishReason = "";
    private long? promptTokens;
    private long? completionTokens;

    internal async Task<AiCompletion> ReadAsync(Stream input, AiRequestTimeout timeout,
        Func<string, CancellationToken, Task> onDelta, CancellationToken cancellationToken)
    {
        using var line = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0L;
        while (true)
        {
            int count;
            try
            {
                count = await input.ReadAsync(buffer, timeout.Token);
            }
            catch (Exception error) when (finishReason == "stop" && !cancellationToken.IsCancellationRequested &&
                error is IOException or HttpRequestException or OperationCanceledException)
            {
                return Finish();
            }
            if (count == 0)
            {
                return Finish();
            }
            timeout.RecordActivity();
            total += count;
            if (total > responseLimit)
            {
                throw new AiProviderException("AI_RESPONSE_TOO_LARGE", true);
            }

            var offset = 0;
            while (offset < count)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', offset, count - offset);
                var end = newline < 0 ? count : newline;
                line.Write(buffer, offset, end - offset);
                if (newline < 0)
                {
                    break;
                }
                var text = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
                line.SetLength(0);
                offset = newline + 1;
                if (text.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length > 0)
                    {
                        data.Append('\n');
                    }
                    var start = text.Length > 5 && text[5] == ' ' ? 6 : 5;
                    data.Append(text, start, text.Length - start);
                }
                else if (text.Length == 0 && data.Length > 0)
                {
                    var frame = data.ToString();
                    data.Clear();
                    if (frame == "[DONE]")
                    {
                        return Finish();
                    }
                    var delta = ReadFrame(frame);
                    if (delta is { Length: > 0 })
                    {
                        await onDelta(delta, cancellationToken);
                    }
                }
            }
        }
    }

    private string? ReadFrame(string frame)
    {
        if (JsonNode.Parse(frame) is not JsonObject message || message["error"] is not null ||
            message["choices"] is not JsonArray choices || choices.Count > 1)
        {
            throw new AiProviderException("AI_RESPONSE_INVALID", true);
        }
        if (message["usage"] is JsonObject usage)
        {
            promptTokens = UsageCount(usage["prompt_tokens"]) ?? promptTokens;
            completionTokens = UsageCount(usage["completion_tokens"]) ?? completionTokens;
        }
        if (choices.Count == 0)
        {
            return null;
        }
        if (choices[0] is not JsonObject choice || choice["delta"] is JsonObject { } update && update["tool_calls"] is not null)
        {
            throw new AiProviderException("AI_RESPONSE_INVALID", true);
        }
        var content = choice["delta"] is JsonObject delta && delta["content"] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : null;
        if (content is not null)
        {
            if (finishReason.Length != 0 || content.Length > MAX_ANSWER_LENGTH - answer.Length)
            {
                throw new AiProviderException("AI_RESPONSE_TOO_LARGE", true);
            }
            answer.Append(content);
        }
        if (choice["finish_reason"] is JsonValue reason && reason.TryGetValue<string>(out var finish))
        {
            finishReason = finish;
        }
        return content;
    }

    private AiCompletion Finish()
    {
        if (finishReason != "stop")
        {
            var code = finishReason == "length" ? "AI_OUTPUT_LIMIT_REACHED" : "AI_RESPONSE_INTERRUPTED";
            throw new AiProviderException(code, finishReason != "length", promptTokens, completionTokens);
        }
        var text = answer.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new AiProviderException("AI_RESPONSE_INVALID", promptTokens: promptTokens, completionTokens: completionTokens);
        }
        return new()
        {
            Message = new() { ["role"] = "assistant", ["content"] = text },
            PromptTokens = promptTokens, CompletionTokens = completionTokens, FinishReason = finishReason
        };
    }

    private static long? UsageCount(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var count) && count is >= 0 and <= int.MaxValue ? count : null;
}
