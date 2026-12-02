using Yohuke.LiveRecorder.Application.Library;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentSourceSnapshot
{
    public string Id { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string OwnerId { get; init; } = "";
    public int Revision { get; init; }
    public DateTime AsOfUtc { get; init; }
    public double EndMs { get; init; }
    public string Pattern { get; init; } = "";
    public TimelineGap[] Gaps { get; init; } = [];
    public AgentPinnedSource[] Sources { get; init; } = [];
}
