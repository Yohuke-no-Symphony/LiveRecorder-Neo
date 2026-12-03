namespace Yohuke.LiveRecorder.Infrastructure.Storage;

internal sealed class SessionArchivePurgeJournal
{
    public string SessionId { get; set; } = "";
    public string SessionDirectory { get; set; } = "";
    public string[] SourceDirectories { get; set; } = [];
}
