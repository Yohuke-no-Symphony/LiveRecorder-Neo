namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>问答回合的反问、已选证据或完成的回答。</summary>
public sealed record OperationsQuestionAnswer
{
    public string Text { get; init; } = "";
    public IReadOnlyList<string> EvidenceIds { get; init; } = [];
    public OperationsQuestionClarification? Clarification { get; init; }
}
