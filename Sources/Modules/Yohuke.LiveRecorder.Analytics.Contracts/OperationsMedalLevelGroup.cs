namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>同一牌子等级组内的样本、付费及互动汇总。</summary>
public sealed record OperationsMedalLevelGroup(
    string Kind, int? FromLevel, long Samples, long PayingSamples, decimal ObservedAmount, long Interactions)
{
    public decimal PayingRate => (decimal)PayingSamples / Samples;
    public decimal AmountPerSample => ObservedAmount / Samples;
    public decimal InteractionsPerSample => (decimal)Interactions / Samples;
}
