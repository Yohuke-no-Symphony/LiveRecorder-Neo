namespace Yohuke.LiveRecorder.Http.Tests;

internal sealed class ArchiveOverviewTestTimeProvider(DateTimeOffset current) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => current;
}
