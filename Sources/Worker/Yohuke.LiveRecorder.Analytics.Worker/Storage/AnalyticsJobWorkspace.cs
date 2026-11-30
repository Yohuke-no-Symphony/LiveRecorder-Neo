using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Storage;

internal sealed class AnalyticsJobWorkspace(AnalyticsWorkspace workspace, string directory, DriveInfo drive,
    AnalyticsWorkerConfiguration configuration) : IDisposable
{
    internal string DirectoryPath { get; } = directory;
    internal DriveInfo Drive { get; } = drive;
    internal AnalyticsWorkerConfiguration Configuration { get; } = configuration;
    internal long ReservedBytes { get; set; }
    internal long PendingBytes { get; set; }
    internal bool Finished { get; set; }

    internal void Reserve(long bytes) => workspace.Reserve(this, bytes);
    internal void Written(int bytes) => workspace.Written(this, bytes);
    internal void ReleaseInputs(long bytes) => workspace.ReleaseInputs(this, bytes);

    public void Dispose() => workspace.Close(this);
}
