using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Application.Agent;

/// <summary>会话历史、已发布文件和下一页游标的快照。</summary>
public sealed record AgentConversationPage(
    AgentConversation Conversation,
    IReadOnlyList<AgentTurn> Turns,
    IReadOnlyList<AgentArtifact> Artifacts,
    string? NextBefore);
