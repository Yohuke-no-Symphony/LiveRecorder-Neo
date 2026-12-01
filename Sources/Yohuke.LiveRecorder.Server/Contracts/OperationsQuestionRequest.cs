namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>在报表上发起一轮问答。</summary>
public sealed record OperationsQuestionRequest(string ClientTurnId, string Question);
