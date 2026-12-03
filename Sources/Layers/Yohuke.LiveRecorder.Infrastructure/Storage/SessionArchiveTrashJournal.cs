using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Storage;

internal sealed class SessionArchiveTrashJournal
{
    public required TrashEntry Entry { get; set; }
    public SessionArchiveState OriginalState { get; set; }
}
