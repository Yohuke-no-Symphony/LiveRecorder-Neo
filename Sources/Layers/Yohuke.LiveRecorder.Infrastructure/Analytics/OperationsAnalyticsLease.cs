namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>受节点凭据及执行代次约束的传输身份。</summary>
public sealed record OperationsAnalyticsLease(string JobId, string WorkerId, int Attempt, string Token);
