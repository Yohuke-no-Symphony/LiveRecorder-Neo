namespace Yohuke.LiveRecorder.Infrastructure.Files;

internal sealed class EventArchiveSnapshot(FileStream stream, IReadOnlyList<EventIndexBlock> blocks, long committedLength,
    IReadOnlyDictionary<long, string>? guardPurchases = null) : IAsyncDisposable
{
    internal FileStream Stream { get; } = stream;
    internal IReadOnlyList<EventIndexBlock> Blocks { get; } = blocks;
    internal long CommittedLength { get; } = committedLength;
    internal IReadOnlyDictionary<long, string>? GuardPurchases { get; } = guardPurchases;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Stream.DisposeAsync();
}
