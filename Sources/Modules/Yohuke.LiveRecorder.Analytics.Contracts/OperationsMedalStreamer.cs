namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>一个持牌主播在报告可用观众勋章墙中的分布。</summary>
public sealed record OperationsMedalStreamer(
    string StreamerUid, string StreamerName, string MedalName, string Scope, long Users,
    decimal Share, OperationsMedalLevelCount[] Levels);
