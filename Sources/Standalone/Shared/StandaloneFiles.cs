using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Yohuke.LiveRecorder.Standalone;

internal static class StandaloneFiles
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal const string MARKER = ".standalone-instance.json";
    internal const string DESKTOP_LOCK = ".standalone-desktop.lock";
    internal const string HOST_LOCK = ".standalone-host.lock";
    internal const string MIGRATION = ".standalone-migration.json";
    internal static string Platform => OperatingSystem.IsWindows() ? "win-x64" : "osx-arm64";
    internal static string Binary(string path) => OperatingSystem.IsWindows() ? path + ".exe" : path;

    internal static T Read<T>(string path)
    {
        RejectLink(path);
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new InvalidDataException($"文件无效：{Path.GetFileName(path)}");
    }

    internal static void Save<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = CreatePrivate(temporary))
            {
                JsonSerializer.Serialize(stream, value, Json);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static FileStream CreatePrivate(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return new FileStream(path, options);
    }

    internal static void SecureDirectory(string path)
    {
        RejectLink(path);
        var directory = Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    internal static void RejectLink(string path)
    {
        if (new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null ||
            (Path.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
        {
            throw new IOException($"数据目录不能包含链接：{path}");
        }
    }

    internal static string ConfigPath(string config)
    {
        var path = Path.GetFullPath(config);
        if (!Path.GetFileName(path).Equals("settings.json", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("配置文件必须是所选数据目录下的 settings.json。");
        }
        var root = Canonical(Path.GetDirectoryName(path)!);
        var program = Canonical(AppContext.BaseDirectory);
        if (new DirectoryInfo(root).Parent is null || Within(root, program) || Within(program, root))
        {
            throw new IOException("请选择独立于程序安装位置的数据目录。");
        }
        return Path.Combine(root, "settings.json");
    }

    internal static string Canonical(string path)
    {
        var info = new DirectoryInfo(Path.GetFullPath(path));
        if (info.Parent is null)
        {
            return info.FullName;
        }
        var parent = Canonical(info.Parent.FullName);
        var resolved = new DirectoryInfo(Path.Combine(parent, info.Name));
        return resolved.LinkTarget is null ? resolved.FullName : resolved.ResolveLinkTarget(true)!.FullName;
    }

    internal static bool Within(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static InstanceManifest Manifest(string root)
    {
        var manifest = Read<InstanceManifest>(Path.Combine(root, MARKER));
        if (manifest.Format != 1 || manifest.Id == Guid.Empty || manifest.Platform is not ("win-x64" or "osx-arm64")
            || string.IsNullOrWhiteSpace(manifest.LastRoot))
        {
            throw new InvalidDataException("桌面数据目录的标记损坏或属于更高版本。");
        }
        return manifest;
    }

    internal static void CheckCandidate(string root, bool allowMigration = false)
    {
        if (!Directory.Exists(root))
        {
            return;
        }
        RejectLink(root);
        if (File.Exists(Path.Combine(root, MIGRATION)) && !allowMigration)
        {
            throw new IOException("此目录有未完成的迁移。请从原安装重新选择该目录以继续。");
        }
        if (File.Exists(Path.Combine(root, MARKER)))
        {
            Manifest(root);
            return;
        }
        foreach (var item in Directory.EnumerateFileSystemEntries(root))
        {
            if (Path.GetFileName(item) is not (DESKTOP_LOCK or HOST_LOCK or ".DS_Store") && !(allowMigration && Path.GetFileName(item) == MIGRATION))
            {
                throw new IOException("所选目录非空，也缺少可识别的桌面安装标记。");
            }
        }
    }

    internal static FileStream Lock(string root, string name)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, name);
        RejectLink(path);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new IOException("此数据目录正被另一桌面实例使用。", error);
        }
    }

    internal static string? ParseConfig(string[] args)
    {
        if (args.Length == 0)
        {
            return null;
        }
        if (args is ["--config", var path] && !string.IsNullOrWhiteSpace(path))
        {
            return ConfigPath(path);
        }
        throw new ArgumentException("启动参数为 --config <数据目录>/settings.json。");
    }
}
