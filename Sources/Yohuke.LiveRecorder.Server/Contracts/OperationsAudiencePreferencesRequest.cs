namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>选定群体或 UID，并指定是否明确重新生成。</summary>
public sealed record OperationsAudiencePreferencesRequest(string? Uid, bool Force = false);
