namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>同一报表上已完成的一轮问答。</summary>
public sealed record OperationsQuestionExchange(string Question, string Answer);
