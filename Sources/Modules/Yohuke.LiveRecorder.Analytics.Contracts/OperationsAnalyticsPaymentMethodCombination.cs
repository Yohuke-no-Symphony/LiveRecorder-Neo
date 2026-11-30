namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>使用这组付费方式产生观测流水的去重用户数。</summary>
public sealed record OperationsAnalyticsPaymentMethodCombination(string[] Methods, long Users);
