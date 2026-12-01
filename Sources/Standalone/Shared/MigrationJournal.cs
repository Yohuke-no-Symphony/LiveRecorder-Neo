namespace Yohuke.LiveRecorder.Standalone;

internal sealed record MigrationJournal(Guid Transaction, Guid Instance, string Source, string[] Entries, bool Publishing);
