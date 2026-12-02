using Xunit;

namespace Yohuke.LiveRecorder.Standalone.Tests;

public sealed class DirectoryTransferTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ylr-standalone-tests-").FullName;

    [Fact]
    public async Task InterruptedPromotionCanRecopyChangedSourceAndRemoveStaleFiles()
    {
        var source = Path.Combine(directory, "source");
        var destination = Directory.CreateDirectory(Path.Combine(directory, "target")).FullName;
        var records = Directory.CreateDirectory(Path.Combine(source, "records")).FullName;
        var id = Guid.NewGuid();
        StandaloneFiles.Save(Path.Combine(source, StandaloneFiles.MARKER), new InstanceManifest(1, id, StandaloneFiles.Platform, source));
        await File.WriteAllTextAsync(Path.Combine(records, "retained"), "before");
        await File.WriteAllTextAsync(Path.Combine(records, "removed"), "before");
        await DirectoryTransfer.CopyAsync(source, destination, _ => { });
        Assert.Throws<IOException>(() => StandaloneFiles.CheckCandidate(destination));

        await File.WriteAllTextAsync(Path.Combine(records, "retained"), "after!");
        File.Delete(Path.Combine(records, "removed"));
        await DirectoryTransfer.CopyAsync(source, destination, _ => { });
        Assert.Equal("after!", await File.ReadAllTextAsync(Path.Combine(destination, "records", "retained")));
        Assert.False(File.Exists(Path.Combine(destination, "records", "removed")));
        Assert.Equal(id, StandaloneFiles.Manifest(destination).Id);
    }

    [Fact]
    public async Task WorkerPreferencesFollowTheInstanceDuringMigration()
    {
        var source = Path.Combine(directory, "source");
        var destination = Directory.CreateDirectory(Path.Combine(directory, "target")).FullName;
        StandaloneFiles.Save(Path.Combine(source, StandaloneFiles.MARKER), new InstanceManifest(1, Guid.NewGuid(), StandaloneFiles.Platform, source));
        var preferences = StandaloneWorkerPreferences.Load(source);
        Assert.True(preferences.IsEnabled("recording"));
        preferences.WithEnabled("recording", false).WithEnabled("agent", false).Save(source);

        await DirectoryTransfer.CopyAsync(source, destination, _ => { });

        var migrated = StandaloneWorkerPreferences.Load(destination);
        Assert.False(migrated.IsEnabled("recording"));
        Assert.False(migrated.IsEnabled("agent"));
        Assert.True(migrated.IsEnabled("transcoding"));
    }

    [Fact]
    public async Task CleanupRequiresUnchangedFilesAndPreservesUnrelatedContent()
    {
        var source = Directory.CreateDirectory(Path.Combine(directory, "source")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(directory, "target")).FullName;
        StandaloneFiles.Save(Path.Combine(source, StandaloneFiles.MARKER), new InstanceManifest(1, Guid.NewGuid(), StandaloneFiles.Platform, source));
        var settings = Path.Combine(source, "settings.json");
        var unrelated = Path.Combine(source, "personal.txt");
        await File.WriteAllTextAsync(settings, "original");
        var receipt = await DirectoryTransfer.CopyAsync(source, target, _ => { });
        await File.WriteAllTextAsync(settings, "edited");
        await File.WriteAllTextAsync(unrelated, "keep");
        await Assert.ThrowsAsync<IOException>(() => DirectoryTransfer.CleanAsync(source, receipt));
        Assert.True(File.Exists(Path.Combine(source, StandaloneFiles.MARKER)));
        await File.WriteAllTextAsync(settings, "original");
        await DirectoryTransfer.CleanAsync(source, receipt);
        Assert.Equal("keep", await File.ReadAllTextAsync(unrelated));
        Assert.False(File.Exists(settings));
    }

    [Fact]
    public void UnknownDirectoryAndOverlappingTargetsAreRejectedBeforeCopy()
    {
        File.WriteAllText(Path.Combine(directory, "personal"), "keep");
        Assert.Throws<IOException>(() => StandaloneFiles.CheckCandidate(directory));
        Assert.Throws<IOException>(() => DirectoryTransfer.RejectOverlap(directory, Path.Combine(directory, "child")));
        Assert.Throws<IOException>(() => DirectoryTransfer.RejectOverlap(Path.Combine(directory, "child"), directory));
        Assert.Single(Directory.EnumerateFiles(directory));
    }

    public void Dispose()
    {
        Directory.Delete(directory, true);
    }
}
