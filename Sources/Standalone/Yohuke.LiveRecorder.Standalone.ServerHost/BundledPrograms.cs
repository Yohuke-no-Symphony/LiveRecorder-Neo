namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class BundledPrograms
{
    private readonly string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    internal static readonly IReadOnlyDictionary<string, string> Workers = new Dictionary<string, string>
    {
        ["recording"] = "ylr-rec-worker", ["transcoding"] = "ylr-tc-worker", ["clip"] = "ylr-clip-worker",
        ["analytics"] = "ylr-analytics-worker", ["ai"] = "ylr-ai-worker"
    };

    internal string Mongo(string name) => Require(Path.Combine(root, "mongodb", name));
    internal string Worker(string kind) => Require(Path.Combine(root, "workers", kind, Workers[kind]));

    internal void ConfigureMedia()
    {
        var media = Path.Combine(root, "media");
        Require(Path.Combine(media, "ffmpeg"));
        Require(Path.Combine(media, "ffprobe"));
        Environment.SetEnvironmentVariable("PATH", media + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
    }

    private static string Require(string path)
    {
        path = StandaloneFiles.Binary(path);
        return File.Exists(path) ? path : throw new FileNotFoundException($"安装包缺少 {Path.GetFileName(path)}。", path);
    }
}
