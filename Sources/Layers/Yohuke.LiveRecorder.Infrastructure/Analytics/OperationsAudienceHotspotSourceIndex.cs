using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record OperationsAudienceHotspotSourceIndex(AiAudienceArchiveSource Source,
    OperationsAnalyticsReportSource FixedSource, long RoomId, string Path, long LastWriteUtcTicks);
