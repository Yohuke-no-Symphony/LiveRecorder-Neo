namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>从指定回合发布分享链接，客户端标识用于安全重试。</summary>
public sealed record AgentShareLinkRequest(string ThroughTurnId, string ClientId, bool AllowUnprivilegedView = false);
