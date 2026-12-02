namespace Yohuke.LiveRecorder.Standalone;

internal sealed record HostRequest(long Id, string Command, StandaloneNetwork? Network = null, string? Component = null,
    bool Reveal = false, bool Reset = false, Guid? Migration = null, string? Directory = null,
    StandaloneWorkerPreferences? WorkerPreferences = null, bool? WorkerEnabled = null);
