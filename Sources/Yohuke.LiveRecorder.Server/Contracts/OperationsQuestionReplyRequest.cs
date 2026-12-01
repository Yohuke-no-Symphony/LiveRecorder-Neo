namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>回答指定轮次中的当前澄清问题。</summary>
public sealed record OperationsQuestionReplyRequest(string ClientReplyId, string ClarificationId, string Reply);
