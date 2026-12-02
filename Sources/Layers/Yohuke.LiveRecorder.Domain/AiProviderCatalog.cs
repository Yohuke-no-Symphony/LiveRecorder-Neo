namespace Yohuke.LiveRecorder.Domain;

/// <summary>供应商连接和分析、Agent 的独立模型指派。</summary>
public sealed record AiProviderCatalog
{
    public int Revision { get; init; }
    public AiProviderInstance[] Providers { get; init; } = [];
    public string AnalyticsProviderId { get; init; } = "";
    public string AnalyticsModel { get; init; } = "";
    public string AnalyticsReasoningEffort { get; init; } = "Default";
    public string[] AgentProviderIds { get; init; } = [];
    public string AgentDefaultProviderId { get; init; } = "";
    public string AgentDefaultModel { get; init; } = "";
    public string AgentDefaultReasoningEffort { get; init; } = "Default";
}
