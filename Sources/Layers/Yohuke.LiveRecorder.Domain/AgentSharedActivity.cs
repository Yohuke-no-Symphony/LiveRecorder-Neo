namespace Yohuke.LiveRecorder.Domain;

/// <summary>快照中可阅读的工具名、状态和正文位置。</summary>
public sealed record AgentSharedActivity(string Name, string State, int DraftOffset);
