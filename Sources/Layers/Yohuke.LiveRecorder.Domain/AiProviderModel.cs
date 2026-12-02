namespace Yohuke.LiveRecorder.Domain;

/// <summary>允许选择的模型名称及其推理强度。</summary>
public sealed record AiProviderModel
{
    public string Id { get; init; } = "";
    public string[] ReasoningEfforts { get; init; } = ["Default"];
}
