using Yohuke.LiveRecorder.AI;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Analytics.Worker.Tests;

internal sealed class AiTestChatClient : IAiChatClient, IAiTextStreamingClient
{
    internal int Calls { get; private set; }
    internal Func<Task<AiCompletion>>? Handler { get; set; }

    public Task<AiCompletion> CompleteAsync(AiSettings settings, string apiKey, JsonArray messages, JsonArray tools, int maxOutputTokens, CancellationToken cancellationToken)
    {
        Calls++;
        return Handler?.Invoke() ?? Task.FromResult(new AiCompletion { Message = new JsonObject { ["role"] = "assistant", ["content"] = "known response" }, PromptTokens = 4, CompletionTokens = 2 });
    }

    public async Task<AiCompletion> StreamAsync(AiSettings settings, string apiKey, JsonArray messages, int maxOutputTokens,
        Func<string, CancellationToken, Task> onDelta, CancellationToken cancellationToken)
    {
        var result = await CompleteAsync(settings, apiKey, messages, new(), maxOutputTokens, cancellationToken);
        await onDelta(result.Message["content"]!.GetValue<string>(), cancellationToken);
        return result;
    }
}
