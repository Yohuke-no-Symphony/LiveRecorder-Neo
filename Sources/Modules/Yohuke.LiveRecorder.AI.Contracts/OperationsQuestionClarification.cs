namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>当前回合需要的补充条件，可提供简短选项。</summary>
public sealed record OperationsQuestionClarification
{
    public string Id { get; init; } = "";
    public string Question { get; init; } = "";
    public IReadOnlyList<string> Options { get; init; } = [];
}
