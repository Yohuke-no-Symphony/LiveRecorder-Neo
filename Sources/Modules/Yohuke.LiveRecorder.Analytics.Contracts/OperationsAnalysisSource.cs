namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>从运营报表跳转到原始直播复盘的场次和冻结区间。</summary>
public sealed record OperationsAnalysisSource(string SessionId, string RoomId, DateTime StartedAtUtc, double FromMs, double ToMs);
