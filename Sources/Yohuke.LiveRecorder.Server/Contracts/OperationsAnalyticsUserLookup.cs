namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>要在当前运营报表中查找的 B 站 UID。</summary>
public sealed record OperationsAnalyticsUserLookup(string Uid);
