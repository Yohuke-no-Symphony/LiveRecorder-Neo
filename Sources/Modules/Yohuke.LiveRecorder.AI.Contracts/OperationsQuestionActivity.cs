namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>可向报表所有者展示的一次工具读取及其有限结果。</summary>
public sealed record OperationsQuestionActivity
{
    public string Id { get; init; } = "";
    public string Tool { get; init; } = "";
    public string State { get; init; } = "";
    public string? InputJson { get; init; }
    public string? OutputJson { get; init; }
    public string? Error { get; init; }
}
