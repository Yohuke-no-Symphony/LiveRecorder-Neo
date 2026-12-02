using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Worker.Common.Storage;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Services;

internal static class AgentServiceAccount
{
    internal static async Task<string> PrepareUnixAsync(WorkerServiceInvocation invocation, CancellationToken ct)
    {
        var config = invocation.Arguments[^1];
        var (root, instance) = await ReadPathsAsync(config, ct);
        var stat = await WorkerServiceProcess.RunAsync("/usr/bin/stat",
            OperatingSystem.IsMacOS() ? ["-f", "%u:%Su", config] : ["-c", "%u:%U", config], ct);
        WorkerServiceProcess.RequireSuccess(stat, "read the Agent settings owner");
        var owner = stat.Output.Trim().Split(':', 2);
        if (owner.Length != 2 || !uint.TryParse(owner[0], out var uid) || uid == 0 ||
            owner[1] is not { Length: > 0 and <= 128 } || owner[1][0] == '-' || !owner[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
        {
            throw new WorkerServiceException("Register the Agent and own its settings as a dedicated non-root service account before installing it.");
        }
        var runner = OperatingSystem.IsLinux() && File.Exists("/usr/sbin/runuser") ? "/usr/sbin/runuser" : "/usr/bin/sudo";
        var test = File.Exists("/bin/test") ? "/bin/test" : "/usr/bin/test";
        var prefix = runner.EndsWith("/runuser", StringComparison.Ordinal) ? new[] { "-u", owner[1], "--" } : ["-n", "-u", owner[1], "--"];
        async Task Check(params string[] command)
        {
            const string OPERATION = "prepare the configured paths as the Agent service account";
            if (Environment.UserName.Equals(owner[1], StringComparison.Ordinal))
            {
                await WorkerServiceProcess.ExecuteAsync(command[0], command[1..], OPERATION, ct);
                return;
            }
            await WorkerServiceProcess.ExecuteAsync(runner, [.. prefix, .. command], OPERATION, ct);
        }
        await Check(test, "-w", Path.GetDirectoryName(config)!);
        await Check(test, "-r", config);
        await Check(test, "-w", config + ".lock");
        await Check("/bin/mkdir", "-p", root, instance);
        await Check("/bin/chmod", "700", instance);
        await Check(test, "-w", instance);
        await Check(test, "-x", invocation.ExecutablePath);
        return owner[1];
    }

    internal static async Task GrantWindowsAsync(string config, string account, CancellationToken ct)
    {
        var (_, instance) = await ReadPathsAsync(config, ct);
        RejectLinks(instance);
        Directory.CreateDirectory(instance);
        var icacls = Path.Combine(Environment.SystemDirectory, "icacls.exe");
        async Task Grant(string path, string access) =>
            await WorkerServiceProcess.ExecuteAsync(icacls, [path, "/grant", account + ":" + access, "/L"], "grant access to the Agent's private files", ct);
        await Grant(instance, "(OI)(CI)M");
        await Grant(config, "M");
        await Grant(config + ".lock", "M");
        await Grant(Path.GetDirectoryName(config)!, "(RX,WD)");
    }

    private static async Task<(string Root, string Instance)> ReadPathsAsync(string config, CancellationToken ct)
    {
        RejectLinks(config);
        if (!File.Exists(config))
        {
            throw new WorkerServiceException("Register the Agent and save its settings before installing the service.");
        }
        using var settings = new WorkerSettingsStore(config, "Agent");
        await settings.LoadAsync(ct);
        var root = settings.Current.Configuration.PythonWorkDirectory;
        if (!Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(settings.Current.Worker.WorkerId))
        {
            throw new WorkerServiceException("Set the registered Agent's PythonWorkDirectory before installing the service.");
        }
        var instance = Path.Combine(root, WorkerContentFingerprint.Create(settings.Current.Worker.WorkerId));
        return (root, instance);
    }

    private static void RejectLinks(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            for (var component = new FileInfo(path) as FileSystemInfo; component is not null; component = Directory.GetParent(component.FullName))
            {
                if (component.LinkTarget is not null || component.Exists && component.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new WorkerServiceException("Use a local Agent service directory without reparse points.");
                }
            }
        }
    }
}
