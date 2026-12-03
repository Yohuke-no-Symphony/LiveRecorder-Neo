namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>同一房间按观测档位划分的互动与付费群体，空档位表示未知。</summary>
public sealed record OperationsGuardGroup(int? GuardLevel, long InteractionUsers, long PayingUsers, decimal? PayingRate,
    long GuardCount, decimal GuardAmount);
