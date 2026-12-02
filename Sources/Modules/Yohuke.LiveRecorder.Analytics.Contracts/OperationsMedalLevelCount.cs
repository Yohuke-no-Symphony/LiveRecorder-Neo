namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>从指定正整数等级开始，连续十级的持牌观众数。</summary>
public sealed record OperationsMedalLevelCount(int FromLevel, long Users);
