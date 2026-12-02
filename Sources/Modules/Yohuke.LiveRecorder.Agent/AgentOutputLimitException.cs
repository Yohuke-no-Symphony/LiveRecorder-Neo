namespace Yohuke.LiveRecorder.Agent;

internal sealed class AgentOutputLimitException(bool hasToolFragments, bool hasReasoning) : IOException("AI_OUTPUT_LIMIT_REACHED")
{
    internal bool HasToolFragments { get; } = hasToolFragments;
    internal bool HasReasoning { get; } = hasReasoning;
}
