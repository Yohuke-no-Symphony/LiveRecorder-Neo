namespace Yohuke.LiveRecorder.Standalone;

internal sealed record StandaloneNetwork(bool AllowLan = false, bool DynamicPort = false, int Port = 9089)
{
    internal static string FilePath(string root) => Path.Combine(root, "standalone", "network.json");

    internal static StandaloneNetwork Load(string root)
    {
        var path = FilePath(root);
        return File.Exists(path) ? StandaloneFiles.Read<StandaloneNetwork>(path) : new StandaloneNetwork();
    }
}
