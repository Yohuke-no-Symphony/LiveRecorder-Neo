using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

internal sealed record ArchiveMedalAudienceObservation(AudienceMedalSnapshot Observation, string? UserName);
