using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class PortableDatabase(string root, BundledPrograms programs, DatabaseCredentials credentials, Action<string> progress)
{
    private string Store => Path.Combine(root, "portable");
    private string Dirty => Path.Combine(Store, "dirty");
    private string Index => Path.Combine(Store, "archive.json");
    private string Swap => Path.Combine(root, "standalone", "database-conversion");
    private string Data => Path.Combine(root, "database");
    internal bool AwaitingConfirmation => Directory.Exists(Swap);

    internal void BeginWrites()
    {
        StandaloneFiles.SecureDirectory(Store);
        StandaloneFiles.Save(Dirty, true);
    }

    internal async Task BackupAsync(LocalMongo mongo, CancellationToken token)
    {
        progress("正在创建跨系统搬机备份…");
        var old = File.Exists(Index) ? StandaloneFiles.Read<PortableArchive>(Index) : null;
        var name = Guid.NewGuid().ToString("N") + ".archive.gz";
        var path = Path.Combine(Store, name);
        try
        {
            await RunToolAsync("mongodump", mongo, ["--db=" + LocalMongo.DATABASE, "--gzip", "--archive=" + path], token);
            if (new FileInfo(path).Length == 0)
            {
                throw new InvalidDataException("MongoDB 导出了空归档。");
            }
            var hash = await HashAsync(path, token);
            await RunToolAsync("mongorestore", mongo, ["--gzip", "--archive=" + path, "--dryRun", "--nsInclude=" + LocalMongo.DATABASE + ".*"], token);
            StandaloneFiles.Save(Index, new PortableArchive(StandaloneFiles.Manifest(root).Id, name, hash));
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        File.Delete(Dirty);
        if (old is not null && SafeName(old.File) && old.File != name)
        {
            File.Delete(Path.Combine(Store, old.File));
        }
    }

    internal async Task PrepareAsync(InstanceManifest manifest, CancellationToken token)
    {
        RejectDatabaseLinks();
        if (manifest.Platform == StandaloneFiles.Platform)
        {
            return;
        }
        progress("正在校验跨系统搬机归档…");
        if (File.Exists(Dirty) || !File.Exists(Index))
        {
            throw new InvalidDataException("搬机备份尚未完成。请在来源系统正常退出后，再复制完整数据目录。");
        }
        var archive = StandaloneFiles.Read<PortableArchive>(Index);
        if (archive.Instance != manifest.Id || !SafeName(archive.File))
        {
            throw new InvalidDataException("搬机备份与所选实例不匹配。");
        }
        var path = Path.Combine(Store, archive.File);
        if (!string.Equals(await HashAsync(path, token), archive.Sha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("搬机备份 SHA-256 校验失败。");
        }
        var old = Path.Combine(Swap, "original");
        var staging = Path.Combine(Swap, "import");
        StandaloneFiles.SecureDirectory(Swap);
        if (Directory.Exists(old))
        {
            if (Directory.Exists(Data))
            {
                Directory.Delete(Data, true);
            }
            Directory.Move(old, Data);
        }
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, true);
        }
        progress("正在从归档重建本机 MongoDB…");
        await using (var imported = await LocalMongo.StartAsync(programs, credentials, staging, token))
        {
            await RunToolAsync("mongorestore", imported, ["--gzip", "--archive=" + path, "--stopOnError", "--nsInclude=" + LocalMongo.DATABASE + ".*"], token);
            await imported.VerifyRestoredAsync(token);
        }
        Directory.Move(Data, old);
        Directory.Move(staging, Data);
        StandaloneFiles.Save(Path.Combine(root, StandaloneFiles.MARKER), manifest with { Platform = StandaloneFiles.Platform });
    }

    internal void Confirm()
    {
        Directory.Delete(Swap, true);
    }

    private void RejectDatabaseLinks()
    {
        foreach (var path in new[] { Store, Data, Swap, Path.Combine(Swap, "original"), Path.Combine(Swap, "import") })
        {
            StandaloneFiles.RejectLink(path);
        }
    }

    private static bool SafeName(string name) => name.EndsWith(".archive.gz", StringComparison.Ordinal)
        && Guid.TryParseExact(name[..^11], "N", out _);

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        StandaloneFiles.RejectLink(path);
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token));
    }

    private async Task RunToolAsync(string name, LocalMongo mongo, string[] arguments, CancellationToken token)
    {
        var config = Path.Combine(root, "standalone", "." + Guid.NewGuid().ToString("N") + ".yaml");
        StandaloneFiles.Save(config, new { uri = mongo.ToolConnection });
        var operation = name == "mongodump" ? "备份数据库" : arguments.Contains("--dryRun") ? "校验归档" : "恢复数据库";
        var elapsed = Stopwatch.StartNew();
        var reporting = new Lock();
        var detail = "";
        void Observe(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }
            var sanitized = Regex.Replace(line, @"mongodb(?:\+srv)?://\S+", "MongoDB", RegexOptions.IgnoreCase);
            lock (reporting)
            {
                detail = sanitized.Length <= 300 ? sanitized : sanitized[..300];
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(1))
                {
                    progress($"{operation}　{detail}");
                    elapsed.Restart();
                }
            }
        }
        try
        {
            int exitCode;
            await using (var tool = new OwnedProcess(programs.Mongo(name), arguments.Append("--config=" + config), root, Observe))
            {
                await tool.WaitAsync(token);
                exitCode = tool.ExitCode;
            }
            if (exitCode != 0)
            {
                throw new IOException($"{operation}失败（{name}，退出码 {exitCode}）。{detail}");
            }
        }
        finally
        {
            File.Delete(config);
        }
    }
}
