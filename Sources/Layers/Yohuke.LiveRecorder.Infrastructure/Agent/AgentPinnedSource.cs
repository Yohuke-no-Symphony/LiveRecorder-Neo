namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed record AgentPinnedSource(string Directory, double OffsetMs, double FromMs, double? ToMs, long Length, string Hash);
