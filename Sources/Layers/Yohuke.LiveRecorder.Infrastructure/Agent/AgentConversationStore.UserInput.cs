using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

public sealed partial class AgentConversationStore
{
    private const int MAX_QUESTION_LENGTH = 2000;
    private const int MAX_OPTION_LABEL_LENGTH = 200;
    private const int MAX_OPTION_DESCRIPTION_LENGTH = 1000;
    private const int MIN_USER_INPUT_OPTIONS = 2;
    private const int MAX_USER_INPUT_OPTIONS = 4;

    private static readonly JsonNode UserInputTool = JsonNode.Parse($$$"""
        {
          "type": "function",
          "function": {
            "name": "{{{AgentUserInput.TOOL_NAME}}}",
            "description": "Ask the operator one question when their choice would materially change the work. Call this tool by itself and wait for the answer before taking dependent actions. Offer distinct options and mark at most one as recommended. The operator may also write their own answer or skip. A skip leaves all options unselected. Write operations require separate approval.",
            "parameters": {
              "type": "object",
              "properties": {
                "question": { "type": "string", "minLength": 1, "maxLength": {{{MAX_QUESTION_LENGTH}}} },
                "options": {
                  "type": "array", "minItems": {{{MIN_USER_INPUT_OPTIONS}}}, "maxItems": {{{MAX_USER_INPUT_OPTIONS}}},
                  "items": {
                    "type": "object",
                    "properties": {
                      "label": { "type": "string", "minLength": 1, "maxLength": {{{MAX_OPTION_LABEL_LENGTH}}} },
                      "description": { "type": "string", "minLength": 1, "maxLength": {{{MAX_OPTION_DESCRIPTION_LENGTH}}} },
                      "recommended": { "type": "boolean" }
                    },
                    "required": ["label"],
                    "additionalProperties": false
                  }
                }
              },
              "required": ["question", "options"],
              "additionalProperties": false
            }
          }
        }
        """)!;

    private static AgentUserInput ReadUserInput(JsonObject args)
    {
        var question = Required(args, "question", MAX_QUESTION_LENGTH).Trim();
        if (args.Count != 2 || args["options"] is not JsonArray { Count: >= MIN_USER_INPUT_OPTIONS and <= MAX_USER_INPUT_OPTIONS } options)
        {
            throw Invalid();
        }
        var choices = new AgentUserInputOption[options.Count];
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasRecommendation = false;
        for (var index = 0; index < options.Count; index++)
        {
            if (options[index] is not JsonObject option || option.Any(field => field.Key is not ("label" or "recommended" or "description")))
            {
                throw Invalid();
            }
            var label = Required(option, "label", MAX_OPTION_LABEL_LENGTH).Trim();
            var description = option.ContainsKey("description") ? Required(option, "description", MAX_OPTION_DESCRIPTION_LENGTH).Trim() : null;
            var recommended = false;
            if (option.TryGetPropertyValue("recommended", out var flag) && (flag is not JsonValue value || !value.TryGetValue(out recommended)))
            {
                throw Invalid();
            }
            if (!labels.Add(label) || recommended && hasRecommendation)
            {
                throw Invalid();
            }
            hasRecommendation |= recommended;
            choices[index] = new(label, description, recommended);
        }
        return new(question, choices, null);
    }

    private async Task<object> RequestUserInputAsync(AgentTurn turn, string callId, JsonObject args, string arguments, CancellationToken ct)
    {
        if (turn.State != "Running")
        {
            throw Conflict();
        }
        var previous = turn.Activities.FirstOrDefault(a => a.Id == callId);
        if (previous is not null)
        {
            if (previous.Name != AgentUserInput.TOOL_NAME || previous.Arguments != arguments || previous.UserInput?.Answer is not { } answer)
            {
                throw Conflict();
            }
            return new { state = previous.State, value = answer };
        }
        turn.Activities.Add(new()
        {
            Id = callId,
            Name = AgentUserInput.TOOL_NAME,
            Arguments = arguments,
            DraftOffset = turn.Draft.Length,
            State = "AwaitingUserInput",
            UserInput = ReadUserInput(args)
        });
        turn.State = "AwaitingUserInput";
        turn.LeaseHash = null;
        turn.LeaseUntilUtc = null;
        await SaveAsync(turn, ct);
        return new { state = turn.State };
    }

    /// <summary>保存会话所有者对指定工具提问的答复并继续原回合。</summary>
    public async Task<AgentTurn> AnswerUserInputAsync(string owner, string id, string turnId, string activityId, JsonObject body, CancellationToken ct)
    {
        await using var guard = await LockAsync(ct);
        await OwnedAsync(id, owner, ct);
        var turn = await Turns.Find(t => t.ConversationId == id && t.Id == turnId && t.OwnerId == owner && t.Kind == "chat" && !t.SharedCopy)
            .FirstOrDefaultAsync(ct) ?? throw Missing();
        var activity = turn.Activities.SingleOrDefault(a => a.Id == activityId && a.Name == AgentUserInput.TOOL_NAME) ?? throw Missing();
        var input = activity.UserInput ?? throw Missing();
        var answer = ReadUserInputAnswer(body, input);
        if (activity.State == "Completed" && input.Answer == answer)
        {
            return turn;
        }
        if (activity.State != "AwaitingUserInput" || turn.State != "AwaitingUserInput")
        {
            throw Conflict();
        }
        activity.UserInput = input with { Answer = answer };
        activity.State = "Completed";
        turn.State = "Queued";
        await SaveAsync(turn, ct);
        return turn;
    }

    private static AgentUserInputAnswer ReadUserInputAnswer(JsonObject body, AgentUserInput input)
    {
        return Required(body, "kind") switch
        {
            "option" when body.Count == 2 && input.Options is { } options && body["optionIndex"] is JsonValue value &&
                value.TryGetValue<int>(out var index) && index >= 0 && index < options.Length => new("option", options[index].Label, index),
            "text" when body.Count == 2 => new("text", Required(body, "text")),
            "skip" when body.Count == 1 => new("skip"),
            _ => throw Invalid()
        };
    }
}
