namespace Yohuke.LiveRecorder.Domain;

/// <summary>用户可选择的回答及其说明。</summary>
public sealed record AgentUserInputOption(string Label, string? Description, bool Recommended);
