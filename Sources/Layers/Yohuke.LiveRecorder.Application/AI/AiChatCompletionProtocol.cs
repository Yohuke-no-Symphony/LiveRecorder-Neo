using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Application.AI;

/// <summary>分析、Agent 及标题共用的 Chat Completions 供应商编码。</summary>
public static class AiChatCompletionProtocol
{
    /// <summary>按已选协议构造每次请求的模型、消息、输出额度与思考参数。</summary>
    public static JsonObject CreatePayload(AiSettings settings, JsonArray messages, int maxOutputTokens, bool stream)
    {
        var payload = new JsonObject
        {
            ["model"] = settings.Model,
            ["messages"] = messages.DeepClone(),
            ["stream"] = stream,
            [settings.Provider == "OpenAI" ? "max_completion_tokens" : "max_tokens"] = maxOutputTokens
        };
        if (settings.Provider == "DeepSeek")
        {
            var mode = settings.ReasoningEffort == "None" ? "Disabled" : settings.ThinkingMode;
            if (mode != "Default")
            {
                payload["thinking"] = new JsonObject { ["type"] = mode.ToLowerInvariant() };
            }
            if (mode == "Disabled")
            {
                return payload;
            }
        }
        if (settings.ReasoningEffort != "Default")
        {
            payload["reasoning_effort"] = settings.ReasoningEffort.ToLowerInvariant();
        }
        return payload;
    }
}
