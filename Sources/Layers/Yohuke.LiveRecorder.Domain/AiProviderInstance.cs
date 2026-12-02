namespace Yohuke.LiveRecorder.Domain;

/// <summary>管理员配置的模型供应商连接。ApiKey 在持久化时只保存密文。</summary>
public sealed record AiProviderInstance
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Preset { get; init; } = "OpenAI";
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";
    public string ApiKey { get; init; } = "";
    public bool HasApiKey { get; init; }
    public bool ClearApiKey { get; init; }
    public string DefaultModel { get; init; } = "";
    public AiProviderModel[] Models { get; init; } = [];
}
