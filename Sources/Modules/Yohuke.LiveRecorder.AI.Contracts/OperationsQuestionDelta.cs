namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>一段已接收的正文，按模型请求号和 UTF-16 正文偏移追加。</summary>
public sealed record OperationsQuestionDelta(int RequestNumber, int Offset, string Text);
