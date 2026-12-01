namespace Yohuke.LiveRecorder.Standalone;

internal sealed record StandaloneWorker(string Kind, string State, bool Online, DateTime? LastSeenAtUtc, string? Error);
