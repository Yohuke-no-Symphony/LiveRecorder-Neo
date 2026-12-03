namespace Yohuke.LiveRecorder.Infrastructure.Storage;

internal sealed class SessionMediaTrashFile
{
    public string OriginalRelativePath { get; set; } = "";
    public string TrashRelativePath { get; set; } = "";
    public bool RetainedInPlace { get; set; }
}
