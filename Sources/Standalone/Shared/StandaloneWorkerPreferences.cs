using System.Collections.Immutable;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed record StandaloneWorkerPreferences
{
    public ImmutableArray<string> DisabledKinds { get; init; } = [];

    internal static bool NeedsInitialSelection(string root) => !File.Exists(Path.Combine(root, "bootstrap.json"));

    internal static StandaloneWorkerPreferences Load(string root)
    {
        var path = FilePath(root);
        return File.Exists(path) ? StandaloneFiles.Read<StandaloneWorkerPreferences>(path) : new();
    }

    internal void Save(string root) => StandaloneFiles.Save(FilePath(root), this);

    internal bool IsEnabled(string kind) => !DisabledKinds.Contains(kind);

    internal StandaloneWorkerPreferences WithEnabled(string kind, bool enabled) => this with
    {
        DisabledKinds = enabled ? DisabledKinds.RemoveAll(disabled => disabled == kind) : DisabledKinds.Add(kind)
    };

    private static string FilePath(string root)
    {
        var directory = Path.Combine(root, "standalone");
        StandaloneFiles.RejectLink(directory);
        var path = Path.Combine(directory, "workers.json");
        StandaloneFiles.RejectLink(path);
        return path;
    }
}
