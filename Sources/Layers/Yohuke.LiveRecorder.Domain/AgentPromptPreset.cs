namespace Yohuke.LiveRecorder.Domain;

/// <summary>账号自己维护的附加提示词。</summary>
public sealed record AgentPromptPreset(string Id, string Name, string Text);
