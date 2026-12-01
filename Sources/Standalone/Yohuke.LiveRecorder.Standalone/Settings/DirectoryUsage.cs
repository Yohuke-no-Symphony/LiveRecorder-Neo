namespace Yohuke.LiveRecorder.Standalone;

internal sealed class DirectoryUsage
{
    internal Dictionary<string, long> Bytes { get; } = new()
    {
        ["录像"] = 0, ["Worker"] = 0, ["数据库"] = 0, ["缓存"] = 0, ["搬机备份"] = 0, ["应用数据及其他"] = 0
    };
    internal int Unreadable { get; private set; }

    internal static DirectoryUsage Read(string root, CancellationToken token)
    {
        var usage = new DirectoryUsage();
        var pending = new Stack<(DirectoryInfo Directory, string? Group)>();
        pending.Push((new(root), null));
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in current.Directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }
                        var group = current.Group ?? entry.Name switch
                        {
                            "records" => "录像", "worker" => "Worker", "database" => "数据库", "cache" => "缓存",
                            "portable" => "搬机备份",
                            _ => "应用数据及其他"
                        };
                        if (entry is DirectoryInfo directory)
                        {
                            pending.Push((directory, group));
                        }
                        else if (entry is FileInfo file)
                        {
                            usage.Bytes[group] = usage.Bytes.GetValueOrDefault(group) + file.Length;
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        usage.Unreadable++;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                usage.Unreadable++;
            }
        }
        return usage;
    }

    internal static string Format(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        var amount = (double)bytes;
        var unit = 0;
        while (amount >= 1024 && unit < units.Length - 1)
        {
            amount /= 1024;
            unit++;
        }
        return $"{amount:0.##} {units[unit]}";
    }
}
