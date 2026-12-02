namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal static class WorkerCatalogs
{
    internal static void Relocate(string oldRoot, string root)
    {
        var workers = Path.Combine(root, "worker");
        if (!Directory.Exists(workers))
        {
            return;
        }
        foreach (var kind in BundledPrograms.Workers.Keys.Append("ai"))
        {
            var directory = Path.Combine(workers, kind);
            StandaloneFiles.RejectLink(directory);
            if (!Directory.Exists(directory))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(directory, "settings.json.*.json"))
            {
                if (!file.EndsWith("-checkpoints.json", StringComparison.Ordinal) && !file.EndsWith(".recording-spools.json", StringComparison.Ordinal))
                {
                    continue;
                }
                var old = StandaloneFiles.Read<string[]>(file);
                var paths = old.Select(value => Rebase(value, oldRoot, root, kind)).ToArray();
                if (!old.SequenceEqual(paths, StringComparer.Ordinal))
                {
                    StandaloneFiles.Save(file, paths);
                }
            }
        }
    }

    private static string Rebase(string value, string oldRoot, string root, string kind)
    {
        var portable = value.Replace('\\', '/');
        var target = Path.Combine(root, "worker", kind);
        foreach (var source in new[] { oldRoot, root })
        {
            var prefix = source.Replace('\\', '/').TrimEnd('/') + "/worker/" + kind + "/";
            if (portable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var path = Path.GetFullPath(Path.Combine(target, portable[prefix.Length..]));
                if (StandaloneFiles.Within(path, target))
                {
                    return path;
                }
            }
        }
        throw new InvalidDataException($"节点 {kind} 的检查点位于实例数据目录以外。");
    }
}
