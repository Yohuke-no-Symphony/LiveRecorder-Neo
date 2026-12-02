using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Yohuke.LiveRecorder.Agent;

internal static class AgentOutputContinuation
{
    internal const int MAX_CONTINUATIONS = 3;

    internal static void AppendInstructions(JsonArray messages, string mode, string draft, int maxTokens)
    {
        if (draft.Length > 0)
        {
            var start = Math.Max(0, draft.Length - 8192);
            if (char.IsLowSurrogate(draft[start]))
            {
                start++;
            }
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = draft[start..] });
        }
        var instruction = mode switch
        {
            "tools" => "An incomplete tool call was discarded without execution. If still needed, request one complete tool call with short arguments. Reuse existing receipts.",
            "write" => "Continue the visible answer directly after its final character. Do not repeat its opening, headings, or preceding text. Finish concisely using the evidence already obtained.",
            _ => "The last request exhausted its output budget before producing an answer. Keep reasoning short. Return a short answer or one compact necessary tool call using existing receipts."
        };
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = $"Output limit per request: {maxTokens} tokens. {instruction}" });
    }

    internal static string ToolSignature(string name, JsonObject args)
    {
        var canonical = Sort(args)!.ToJsonString();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name + "\n" + canonical)));
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => KeyValuePair.Create(pair.Key, Sort(pair.Value)))),
        JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
        _ => node?.DeepClone()
    };
}
