namespace Yohuke.LiveRecorder.Standalone;

internal sealed record StandaloneStatus(string State, string? Error, int WebPort, StandaloneNetwork Network, StandaloneWorker[] Workers);
