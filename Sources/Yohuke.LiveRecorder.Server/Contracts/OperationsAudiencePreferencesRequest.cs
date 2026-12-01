namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>指定是否重新生成，并允许旧客户端传入已有报表的受众 UID。</summary>
public sealed record OperationsAudiencePreferencesRequest(string? Uid, bool Force = false);
