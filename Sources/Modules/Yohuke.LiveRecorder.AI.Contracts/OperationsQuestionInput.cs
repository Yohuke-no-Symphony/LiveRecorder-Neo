namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>从旧运营报表问答记录读取原始提问和上下文。</summary>
public sealed record OperationsQuestionInput
{
    public string Question { get; init; } = "";
    public string Language { get; init; } = "zh-CN";
    public string? PreferenceSummary { get; init; }
    public IReadOnlyList<OperationsQuestionExchange> History { get; init; } = [];
    public IReadOnlyList<OperationsQuestionReply> Replies { get; init; } = [];
}
