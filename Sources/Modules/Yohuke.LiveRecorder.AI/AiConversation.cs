using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

internal static class AiConversation
{
    internal static JsonArray History(AiAnalysisMemory memory) =>
        JsonNode.Parse(memory.ConversationJson) as JsonArray ?? throw new InvalidDataException();

    internal static JsonArray Messages(AiAnalysisMemory memory, string systemPrompt)
    {
        var messages = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = memory.InitialPromptJson });
        foreach (var message in History(memory))
        {
            messages.Add(message?.DeepClone());
        }
        return messages;
    }

    internal static int Estimate(JsonArray messages, JsonArray tools) =>
        AiAnalysisPolicy.EstimateTokens(messages.ToJsonString() + tools.ToJsonString());

    internal static JsonObject ToolReply(string callId, JsonNode response) => new()
    {
        ["role"] = "tool", ["tool_call_id"] = callId, ["content"] = response.ToJsonString(AiAnalysisContexts.JsonOptions)
    };

    internal static void Append(AiAnalysisMemory memory, JsonArray turn)
    {
        var history = History(memory);
        foreach (var message in turn)
        {
            history.Add(message?.DeepClone());
        }
        memory.ConversationJson = history.ToJsonString(AiAnalysisContexts.JsonOptions);
    }
}
