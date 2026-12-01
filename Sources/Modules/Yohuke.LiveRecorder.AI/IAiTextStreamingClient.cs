using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

/// <summary>接收模型最终回答的正文增量和终止用量。</summary>
public interface IAiTextStreamingClient
{
    /// <summary>仅发送正文增量，返回已确认终止的完整响应。</summary>
    Task<AiCompletion> StreamAsync(AiSettings settings, string apiKey, JsonArray messages, int maxOutputTokens,
        Func<string, CancellationToken, Task> onDelta, CancellationToken cancellationToken);
}
