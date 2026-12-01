namespace Yohuke.LiveRecorder.Infrastructure.Files;

internal sealed record ArchivedGuardPurchaseLookup(IReadOnlyList<ArchivedGuardObservation> Observations,
    IReadOnlyDictionary<long, string> Identities)
{
    internal long EstimatedSize => Observations.Sum(item => item.EstimatedSize) +
        Identities.Values.Sum(identity => 64L + identity.Length * 2L);
}
