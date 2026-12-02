namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed record AgentIdentityPosition(long Length, long Created, long Modified, long Committed, string Tail);
