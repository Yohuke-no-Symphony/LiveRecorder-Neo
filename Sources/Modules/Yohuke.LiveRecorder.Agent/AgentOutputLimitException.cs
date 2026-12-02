namespace Yohuke.LiveRecorder.Agent;

internal sealed class AgentOutputLimitException(bool hasToolFragments) : IOException("AI_OUTPUT_LIMIT_REACHED")
{
    internal bool HasToolFragments { get; } = hasToolFragments;
}
