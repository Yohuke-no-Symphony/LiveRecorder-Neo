namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

internal sealed record PlatformArchiveCleanupJournal(string StreamerId, long RoomId, string StreamerUid,
    string Kind, DateTime? BeforeUtc, bool ResetComments);
