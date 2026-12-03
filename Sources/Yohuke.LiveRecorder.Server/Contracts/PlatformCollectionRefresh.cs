namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>为主播安排指定类型的补采。</summary>
public sealed record PlatformCollectionRefresh(string Kind);
