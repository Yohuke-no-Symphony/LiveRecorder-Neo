using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>一次提交供应商与两个独立的运行配置。</summary>
public sealed record AiConfigurationRequest(AiProviderCatalog Catalog, AiSettings Analytics, AiSettings Agent);
