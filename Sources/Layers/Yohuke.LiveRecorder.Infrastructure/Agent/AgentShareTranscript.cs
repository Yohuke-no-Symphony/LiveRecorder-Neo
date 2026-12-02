using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal static class AgentShareTranscript
{
    internal static AgentSharedTurn Capture(AgentTurn turn, string rowId, AgentConversationShare share, IEnumerable<string> files)
    {
        var row = new AgentSharedTurn
        {
            Id = rowId, ShareId = share.Id, Revision = share.Revision, ConversationId = share.ConversationId,
            CreatedAtUtc = turn.CreatedAtUtc, Question = turn.Question, Draft = turn.Draft, Mentions = turn.Mentions,
            Model = turn.Model, State = turn.State, Guidance = [.. turn.Guidance], GuidanceMentions = [.. turn.GuidanceMentions],
            GuidanceActivityCounts = [.. turn.GuidanceActivityCounts], GuidanceOffsets = [.. turn.GuidanceOffsets], ArtifactIds = files.ToArray(),
            Activities = turn.Activities.Select(a => new AgentSharedActivity(a.Name, a.State, a.DraftOffset)
            {
                UserInput = a.UserInput?.ToTranscript()
            }).ToArray()
        };
        if (turn.LegacyJson is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(turn.LegacyJson);
                IncludeClarifications(row, document.RootElement);
            }
            catch (JsonException)
            {
                return row;
            }
        }
        return row;
    }

    private static void IncludeClarifications(AgentSharedTurn row, JsonElement history)
    {
        if (history.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        history.TryGetProperty("displayNames", out var labels);
        string Display(string text) => Regex.Replace(text, @"\[\[(?:room:\d+|user:[a-f0-9]+)\]\]",
            m => labels.ValueKind == JsonValueKind.Object ? Text(labels, m.Value) ?? m.Value : m.Value);
        var prefix = new StringBuilder();
        var guidance = new List<string>();
        var offsets = new List<int>();
        if (history.TryGetProperty("replies", out var replies) && replies.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in replies.EnumerateArray())
            {
                if (Text(item, "question") is { } question && Text(item, "reply") is { } reply)
                {
                    prefix.Append(Display(question)).Append("\n\n");
                    offsets.Add(prefix.Length);
                    guidance.Add(reply);
                }
            }
        }
        if (history.TryGetProperty("clarification", out var clarification) && Text(clarification, "question") is { } pending)
        {
            prefix.Append(Display(pending)).Append("\n\n");
            if (clarification.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
            {
                foreach (var option in options.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.String))
                {
                    prefix.Append("- ").Append(Display(option.GetString()!)).Append('\n');
                }
            }
        }
        if (prefix.Length > 0)
        {
            row.GuidanceActivityCounts.InsertRange(0, Enumerable.Repeat(row.Activities.Length, guidance.Count));
            row.GuidanceOffsets = [.. offsets, .. row.GuidanceOffsets.Select(i => i + prefix.Length)];
            row.GuidanceMentions.InsertRange(0, guidance.Select(_ => Array.Empty<OperationsQuestionMention>()));
            row.Guidance.InsertRange(0, guidance);
            row.Draft = prefix + row.Draft;
        }
    }

    private static string? Text(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() : null;
}
