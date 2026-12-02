namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed record AgentIdentityCheckpoint
{
    public string Id { get; init; } = "";
    public string Projection { get; init; } = "";
    public string Generation { get; init; } = "";
    public AgentIdentityPosition[] Sources { get; init; } = [];
}
