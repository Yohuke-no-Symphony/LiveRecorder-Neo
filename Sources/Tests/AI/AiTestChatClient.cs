using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI.Tests;

internal sealed class AiTestChatClient(Func<int, JsonArray, AiCompletion> respond) : IAiChatClient
{
    internal int Calls { get; private set; }
    internal List<int> OutputLimits { get; } = [];
    internal string[] ToolNames { get; private set; } = [];

    public Task<AiCompletion> CompleteAsync(AiSettings settings, string apiKey, JsonArray messages, JsonArray tools, int maxOutputTokens, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        OutputLimits.Add(maxOutputTokens);
        ToolNames = tools.Select(tool => tool!["function"]!["name"]!.GetValue<string>()).ToArray();
        return Task.FromResult(respond(Calls, messages));
    }
}
