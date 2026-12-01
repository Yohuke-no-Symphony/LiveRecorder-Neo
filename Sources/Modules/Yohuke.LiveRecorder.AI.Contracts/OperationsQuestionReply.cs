namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>与同一回合中一次反问绑定的用户答复。</summary>
public sealed record OperationsQuestionReply(string ClientReplyId, string ClarificationId, string Question, string Reply);
