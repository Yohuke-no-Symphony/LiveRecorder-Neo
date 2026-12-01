using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record OperationsAudienceHotspotSnapshot(string CacheKey, string Revision, string[] AvailableSourceIds,
    AiHotspotWindow[] Hotspots, AiHotspotWindow[] Baselines);
