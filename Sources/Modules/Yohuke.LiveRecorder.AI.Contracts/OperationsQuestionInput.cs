namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>随问答回合固定并交给 AI 节点的提问和上下文。</summary>
public sealed record OperationsQuestionInput
{
    public const int EXECUTION_VERSION = 6;
    public const int MAX_QUESTION_LENGTH = 4000;
    public const int MAX_ANSWER_LENGTH = 65536;
    public const int MAX_ACTIVITY_DETAILS_LENGTH = 16384;
    public const int MAX_TOOL_CALLS = 64;
    public const int MAX_DELTA_LENGTH = 4096;

    public string Question { get; init; } = "";
    public string Language { get; init; } = "zh-CN";
    public string? PreferenceSummary { get; init; }
    public IReadOnlyList<OperationsQuestionExchange> History { get; init; } = [];
    public IReadOnlyList<OperationsQuestionReply> Replies { get; init; } = [];
}
