namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>完成观察窗口的首次发言用户，以及其中再次发言的用户数。</summary>
public sealed record OperationsAnalyticsRevisit(long EligibleUsers = 0, long ReturningUsers = 0);
