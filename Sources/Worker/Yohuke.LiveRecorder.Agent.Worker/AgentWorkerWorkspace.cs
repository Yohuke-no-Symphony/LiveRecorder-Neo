using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Worker.Common.Storage;

namespace Yohuke.LiveRecorder.Agent.Worker;

internal sealed class AgentWorkerWorkspace
{
    internal string PythonExecutable { get; }
    internal string WorkDirectory { get; }
    internal string Root { get; }

    internal AgentWorkerWorkspace(WorkerConfiguration config, WorkerConnectionOptions options)
    {
        var packaged = Path.Combine(AppContext.BaseDirectory, "python", OperatingSystem.IsWindows() ? "python.exe" : "bin/python3");
        PythonExecutable = string.IsNullOrWhiteSpace(config.PythonExecutable) ? packaged : config.PythonExecutable;
        if (!Path.IsPathFullyQualified(PythonExecutable) || !File.Exists(PythonExecutable))
        {
            throw new InvalidDataException("Configure an installed Python executable or install the bundled Python runtime.");
        }
        if (!Path.IsPathFullyQualified(config.PythonWorkDirectory))
        {
            throw new InvalidDataException("Configure an absolute Python workspace directory.");
        }
        WorkDirectory = Path.GetFullPath(config.PythonWorkDirectory);
        CreateDirectory(WorkDirectory);
        var binding = WorkerContentFingerprint.Create(options.WorkerId);
        var instance = Path.Combine(WorkDirectory, binding);
        CreateDirectory(instance);
        Root = Path.Combine(instance, "workspaces");
        CreateDirectory(Root);
    }

    internal string DirectoryFor(string? id)
    {
        var path = Path.Combine(Root, Segment(id));
        CreateDirectory(path);
        return path;
    }

    internal static string Segment(string? value)
    {
        if (value is not { Length: > 0 and <= 128 } || !value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new InvalidDataException("Invalid Agent workspace or job identifier.");
        }
        return value;
    }

    private static void CreateDirectory(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.LinkTarget is not null || info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidDataException("The Agent workspace contains a link.");
        }
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
