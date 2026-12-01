using System.Diagnostics;
using System.Security.Cryptography;

namespace Yohuke.LiveRecorder.Standalone;

internal static class DirectoryTransfer
{
    private static readonly string[] MANAGED =
    [
        StandaloneFiles.MARKER, "settings.json", "bootstrap.json", "installation-token", "keys", "cache",
        "records", "database", "portable", "standalone", "worker", "avatars"
    ];

    internal static async Task<CopiedFile[]> CopyAsync(string source, string target, Action<string> progress)
    {
        var journalFile = Path.Combine(target, StandaloneFiles.MIGRATION);
        var manifest = StandaloneFiles.Manifest(source);
        var entries = MANAGED.Where(name => Path.Exists(Path.Combine(source, name))).ToArray();
        var journal = File.Exists(journalFile) ? StandaloneFiles.Read<MigrationJournal>(journalFile)
            : new MigrationJournal(Guid.NewGuid(), manifest.Id, source, entries, false);
        if (journal.Instance != manifest.Id || journal.Source != source || journal.Transaction == Guid.Empty
            || journal.Entries.Any(entry => !MANAGED.Contains(entry, StringComparer.Ordinal)))
        {
            throw new IOException("目标目录的未完成迁移属于另一个安装。");
        }
        var stageName = ".standalone-transfer-" + journal.Transaction.ToString("N");
        var stage = Path.Combine(target, stageName);
        foreach (var item in Directory.EnumerateFileSystemEntries(target))
        {
            var name = Path.GetFileName(item);
            if (name is not (StandaloneFiles.DESKTOP_LOCK or StandaloneFiles.HOST_LOCK or StandaloneFiles.MIGRATION or ".DS_Store") &&
                name != stageName && !(journal.Publishing && journal.Entries.Contains(name, StringComparer.Ordinal)))
            {
                throw new IOException("目标目录中存在与此次迁移无关的文件。");
            }
        }
        StandaloneFiles.Save(journalFile, journal);
        StandaloneFiles.SecureDirectory(stage);
        if (journal.Publishing)
        {
            foreach (var name in journal.Entries)
            {
                if (Path.Exists(Path.Combine(target, name)))
                {
                    Move(Path.Combine(target, name), Path.Combine(stage, name));
                }
            }
        }
        journal = journal with { Entries = entries, Publishing = false };
        StandaloneFiles.Save(journalFile, journal);
        var files = new List<CopiedFile>();
        var clock = Stopwatch.StartNew();
        progress("正在检查迁移所需空间…");
        long required = 0;
        foreach (var file in EnumerateFiles(source, entries))
        {
            var destination = new FileInfo(Path.Combine(stage, Path.GetRelativePath(source, file.FullName)));
            required = checked(required + (destination.Exists && destination.Length == file.Length ? 0 : file.Length));
        }
        if (new DriveInfo(target).AvailableFreeSpace < required)
        {
            throw new IOException($"目标磁盘空间不足，尚需 {required:N0} 字节。");
        }
        foreach (var name in Directory.EnumerateFileSystemEntries(stage))
        {
            if (!entries.Contains(Path.GetFileName(name), StringComparer.Ordinal))
            {
                DeleteOwned(name);
            }
        }
        foreach (var name in entries)
        {
            await CopyEntryAsync(Path.Combine(source, name), Path.Combine(stage, name));
        }
        StandaloneFiles.Save(journalFile, journal with { Publishing = true });
        foreach (var name in entries)
        {
            Move(Path.Combine(stage, name), Path.Combine(target, name));
        }
        Directory.Delete(stage);
        return files.ToArray();

        async Task CopyEntryAsync(string from, string to)
        {
            StandaloneFiles.RejectLink(from);
            StandaloneFiles.RejectLink(to);
            if (Directory.Exists(from))
            {
                Directory.CreateDirectory(to);
                foreach (var stale in Directory.EnumerateFileSystemEntries(to))
                {
                    if (!Path.Exists(Path.Combine(from, Path.GetFileName(stale))))
                    {
                        DeleteOwned(stale);
                    }
                }
                foreach (var child in Directory.EnumerateFileSystemEntries(from))
                {
                    await CopyEntryAsync(child, Path.Combine(to, Path.GetFileName(child)));
                }
                return;
            }
            var relative = Path.GetRelativePath(source, from);
            if (clock.ElapsedMilliseconds > 750)
            {
                progress($"正在迁移并校验 {relative}");
                clock.Restart();
            }
            var expected = await HashAsync(from);
            if (!File.Exists(to) || new FileInfo(from).Length != new FileInfo(to).Length || await HashAsync(to) != expected)
            {
                var tmp = to + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await using (var output = StandaloneFiles.CreatePrivate(tmp))
                    await using (var input = File.OpenRead(from))
                    {
                        await input.CopyToAsync(output);
                        output.Flush(true);
                    }
                    if (await HashAsync(tmp) != expected)
                    {
                        throw new IOException($"复制校验失败：{relative}");
                    }
                    File.Move(tmp, to, true);
                }
                finally
                {
                    File.Delete(tmp);
                }
            }
            files.Add(new CopiedFile(relative, expected));
        }
    }

    internal static void RejectOverlap(string source, string target)
    {
        if (StandaloneFiles.Within(source, target) || StandaloneFiles.Within(target, source))
        {
            throw new IOException("迁移源和目标目录不能相同或互相包含。");
        }
    }

    internal static void CheckSpace(string source, string target)
    {
        var entries = MANAGED.Where(name => Path.Exists(Path.Combine(source, name)));
        var size = EnumerateFiles(source, entries).Sum(file => file.Exists ? file.Length : 0L);
        if (new DriveInfo(target).AvailableFreeSpace < size)
        {
            throw new IOException($"目标磁盘空间不足，需要约 {size:N0} 字节。");
        }
    }

    private static IEnumerable<FileInfo> EnumerateFiles(string root, IEnumerable<string> entries)
    {
        foreach (var name in entries)
        {
            var path = Path.Combine(root, name);
            StandaloneFiles.RejectLink(path);
            if (Directory.Exists(path))
            {
                foreach (var file in EnumerateFiles(path, Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName)!))
                {
                    yield return file;
                }
            }
            else
            {
                yield return new FileInfo(path);
            }
        }
    }

    internal static async Task CleanAsync(string root, CopiedFile[] files)
    {
        root = StandaloneFiles.Canonical(root);
        var directories = new HashSet<string>();
        foreach (var item in files)
        {
            var path = CheckedPath(root, item.Relative);
            if (File.Exists(path) && await HashAsync(path) != item.Sha256)
            {
                throw new IOException("旧目录在迁移后有变化，已保留旧副本。");
            }
        }
        foreach (var item in files)
        {
            var path = CheckedPath(root, item.Relative);
            File.Delete(path);
            for (var parent = Path.GetDirectoryName(path); parent != root && parent is not null; parent = Path.GetDirectoryName(parent))
            {
                directories.Add(parent);
            }
        }
        foreach (var directory in directories.OrderByDescending(value => value.Length))
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
    }

    private static string CheckedPath(string root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        var segments = relative.Replace('\\', '/').Split('/');
        if (Path.IsPathRooted(relative) || segments.Any(segment => segment is "" or "." or "..") || !StandaloneFiles.Within(path, root) || !MANAGED.Contains(segments[0], StringComparer.Ordinal)
            || StandaloneFiles.Canonical(Path.GetDirectoryName(path)!) != Path.GetDirectoryName(path))
        {
            throw new InvalidDataException("旧副本的文件清单无效。");
        }
        StandaloneFiles.RejectLink(path);
        return path;
    }

    private static async Task<string> HashAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }

    private static void Move(string from, string to)
    {
        StandaloneFiles.RejectLink(from);
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to);
        }
    }

    private static void DeleteOwned(string path)
    {
        StandaloneFiles.RejectLink(path);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
        else
        {
            File.Delete(path);
        }
    }
}
