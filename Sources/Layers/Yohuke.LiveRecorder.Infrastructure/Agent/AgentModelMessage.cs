using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal static class AgentModelMessage
{
    internal static JsonNode Question(AgentTurn turn) => Project(turn.Question, turn.Mentions, turn.ModelQuestion);

    internal static JsonNode[] Guidance(AgentTurn turn)
    {
        if (turn.Guidance.Count == 0)
        {
            return turn.ModelGuidance.Select(text => (JsonNode)JsonValue.Create(text)).ToArray();
        }
        return turn.Guidance.Select((text, index) => Project(text, turn.GuidanceMentions.ElementAtOrDefault(index) ?? [],
            turn.ModelGuidance.Count == turn.Guidance.Count ? turn.ModelGuidance[index] : null)).ToArray();
    }

    private static JsonNode Project(string text, OperationsQuestionMention[] mentions, string? modelText)
    {
        if (mentions.Length == 0)
        {
            return JsonValue.Create(string.IsNullOrEmpty(modelText) ? text : modelText);
        }
        var parts = new JsonArray();
        var end = 0;
        foreach (var mention in mentions)
        {
            var field = mention.Kind switch
            {
                "user" => "uid",
                "room" => "roomId",
                "session" => "sessionId",
                "report" => "reportId",
                _ => null
            };
            if (field is null || string.IsNullOrWhiteSpace(mention.Id) || mention.Start < end || mention.Length < 2 ||
                mention.Start > text.Length - mention.Length || text[mention.Start] != '@')
            {
                continue;
            }
            if (mention.Start > end)
            {
                parts.Add(text[end..mention.Start]);
            }
            var reference = new JsonObject { ["kind"] = mention.Kind, [field] = mention.Id };
            if (mention.Kind == "room" && mention.StreamerUid is { Length: > 0 } uid)
            {
                reference["streamerUid"] = uid;
            }
            parts.Add(reference);
            end = mention.Start + mention.Length;
        }
        if (parts.Count == 0)
        {
            return JsonValue.Create(text);
        }
        if (end < text.Length)
        {
            parts.Add(text[end..]);
        }
        return new JsonObject { ["parts"] = parts };
    }
}
