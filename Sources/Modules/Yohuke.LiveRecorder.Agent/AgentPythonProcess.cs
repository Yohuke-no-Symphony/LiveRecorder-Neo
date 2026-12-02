using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yohuke.LiveRecorder.Agent;

internal static class AgentPythonProcess
{
    private const int OUTPUT_LIMIT = 32768;
    private const int TIMEOUT_SECONDS = 120;
    private const string PROBE = """
        import json, os, sys, sysconfig
        exe = sys.executable
        if sys.platform == "darwin":
            exe = os.path.join(os.path.realpath(os.path.dirname(exe)), os.path.basename(exe))
        paths = [sysconfig.get_path(k) for k in ("stdlib","platstdlib","purelib","platlib")]
        paths += [sysconfig.get_config_var("LIBDIR"), os.path.join(sys.base_prefix, "DLLs"),
                  os.path.join(sys.prefix, "lib"), os.path.join(sys.prefix, "Lib")]
        if ".framework/" in exe or ".framework/" in sys.base_prefix:
            paths.append(sys.base_prefix)
        print(json.dumps({"executable":exe, "binary":os.path.realpath(exe),
                          "pythonApp":os.path.join(sys.base_prefix,"Resources","Python.app","Contents","MacOS","Python"),
                          "directory":os.path.realpath(sys.argv[1]), "script":os.path.realpath(sys.argv[2]),
                          "reads":list(dict.fromkeys(os.path.realpath(x) for x in paths if x and os.path.isdir(x)))}))
        """;

    internal static async Task<JsonObject> RunAsync(string interpreter, string directory, string script, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(interpreter) || !File.Exists(interpreter))
        {
            return Failure("Set YLR_AGENT_PYTHON to the absolute path of the trusted Python interpreter.");
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(TIMEOUT_SECONDS));
        try
        {
            var probe = CleanStart(interpreter, Path.GetDirectoryName(interpreter)!);
            Add(probe, "-I", "-B", "-S", "-c", PROBE, Path.GetFullPath(directory), Path.GetFullPath(script));
            var result = await ExecuteAsync(probe, timeout.Token);
            if (result["exitCode"]!.GetValue<int>() != 0)
            {
                return result;
            }
            var info = JsonNode.Parse(result["stdout"]!.GetValue<string>())!;
            directory = info["directory"]!.GetValue<string>();
            script = info["script"]!.GetValue<string>();
            var relative = Path.GetRelativePath(directory, script);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return Failure("The script must be inside the conversation workspace.");
            }
            var executable = info["executable"]!.GetValue<string>();
            var binary = info["binary"]!.GetValue<string>();
            var reads = info["reads"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
            ProcessStartInfo start;
            if (OperatingSystem.IsLinux())
            {
                start = Linux(executable, binary, reads, directory, relative);
            }
            else if (OperatingSystem.IsMacOS())
            {
                start = MacOS(executable, binary, info["pythonApp"]!.GetValue<string>(), reads, directory, script);
            }
            else if (OperatingSystem.IsWindows())
            {
                var assembly = typeof(AgentPythonProcess).Assembly;
                using var resource = assembly.GetManifestResourceStream("AgentWindowsSandbox.py")
                    ?? throw new InvalidDataException("The Windows AppContainer launcher is missing.");
                using var reader = new StreamReader(resource);
                start = CleanStart(interpreter, Path.GetDirectoryName(interpreter)!);
                var bootstrap = await reader.ReadToEndAsync(ct);
                var package = "Yohuke.Agent." + Guid.NewGuid().ToString("N");
                Add(start, "-I", "-B", "-S", "-c", bootstrap, directory, script, package, "run");
                try
                {
                    return await ExecuteAsync(start, timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    start.ArgumentList[^1] = "clean";
                    await ExecuteAsync(start, cleanupTimeout.Token);
                    throw;
                }
            }
            else
            {
                return Failure("Python process isolation is unavailable on this operating system.");
            }
            return await ExecuteAsync(start, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failure("Python execution timed out.");
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return Failure("Cannot run isolated Python: " + error.Message);
        }
    }

    private static ProcessStartInfo Linux(string executable, string binary, string[] reads, string directory, string relative)
    {
        var start = CleanStart("/usr/bin/bwrap", "/");
        Add(start, "--unshare-all", "--unshare-user", "--unshare-net", "--unshare-pid", "--disable-userns", "--cap-drop", "ALL",
            "--die-with-parent", "--new-session", "--clearenv", "--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp");
        var libraries = new[] { "/usr/lib", "/usr/lib64", "/lib", "/lib64", "/usr/share/fonts", "/usr/share/fontconfig",
            "/etc/fonts", "/etc/ld.so.cache" };
        foreach (var path in libraries.Concat(reads).Append(binary).Append(executable).Distinct(StringComparer.Ordinal))
        {
            if (path == "/" || (!File.Exists(path) && !Directory.Exists(path)))
            {
                continue;
            }
            Add(start, "--ro-bind", path, path);
        }
        var venv = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(executable)!, "..", "pyvenv.cfg"));
        if (File.Exists(venv))
        {
            Add(start, "--ro-bind", venv, venv);
        }
        Add(start, "--dir", "/workspace", "--bind", directory, "/workspace", "--chdir", "/workspace",
            "--setenv", "HOME", "/workspace", "--setenv", "TMPDIR", "/tmp", "--setenv", "MPLBACKEND", "Agg",
            "--setenv", "LANG", "C.UTF-8", "--", executable, "-I", "-B", Path.Combine("/workspace", relative));
        return start;
    }

    private static ProcessStartInfo MacOS(string executable, string binary, string pythonApp, string[] reads, string directory, string script)
    {
        var start = CleanStart("/usr/bin/sandbox-exec", directory);
        var profile = new StringBuilder("""
            (version 1)
            (deny default)
            (allow sysctl-read)
            (allow signal (target self))
            (allow file-read* file-map-executable (subpath "/System/Library") (subpath "/usr/lib") (subpath "/Library/Apple/System/Library"))
            (allow file-read* (subpath "/Library/Fonts") (literal "/dev/null") (literal "/dev/random") (literal "/dev/urandom"))
            (allow file-write-data (literal "/dev/null"))
            (allow file-read* file-write* (subpath (param "WORKSPACE")))
            (allow process-exec file-read* file-map-executable (literal (param "PYTHON")) (literal (param "BINARY")))
            """);
        if (File.Exists(pythonApp))
        {
            Add(start, "-D", "FRAMEWORK_PYTHON=" + pythonApp);
            profile.AppendLine().AppendLine("(allow process-exec (literal (param \"FRAMEWORK_PYTHON\")))");
        }
        if (File.Exists("/System/Library/Sandbox/Profiles/dyld-support.sb"))
        {
            profile.AppendLine().AppendLine("(import \"dyld-support.sb\")");
        }
        Add(start, "-D", "WORKSPACE=" + directory, "-D", "PYTHON=" + executable, "-D", "BINARY=" + binary);
        var venv = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(executable)!, "..", "pyvenv.cfg"));
        if (File.Exists(venv))
        {
            Add(start, "-D", "VENV=" + venv);
            profile.AppendLine().AppendLine("(allow file-read* (literal (param \"VENV\")))");
        }
        for (var index = 0; index < reads.Length; index++)
        {
            var path = reads[index];
            if (path == "/")
            {
                throw new InvalidDataException("Invalid Python runtime location.");
            }
            var parameter = "RUNTIME" + index;
            Add(start, "-D", parameter + "=" + path);
            profile.AppendLine().Append("(allow file-read* file-map-executable (subpath (param \"").Append(parameter).AppendLine("\")))");
        }
        Add(start, "-p", profile.ToString(), executable, "-I", "-B", script);
        start.Environment["HOME"] = start.Environment["TMPDIR"] = directory;
        start.Environment["MPLBACKEND"] = "Agg";
        return start;
    }

    private static ProcessStartInfo CleanStart(string executable, string directory)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        start.Environment.Clear();
        if (OperatingSystem.IsWindows())
        {
            start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            start.Environment["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        else
        {
            start.Environment["PATH"] = "/usr/bin:/bin";
            start.Environment["LANG"] = "en_US.UTF-8";
        }
        return start;
    }

    private static void Add(ProcessStartInfo start, params string[] arguments)
    {
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
    }

    private static async Task<JsonObject> ExecuteAsync(ProcessStartInfo start, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("Python did not start.");
        using var cancel = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception) when (process.HasExited)
            {
            }
        });
        process.StandardInput.Close();
        var output = CaptureAsync(process.StandardOutput, ct);
        var errors = CaptureAsync(process.StandardError, ct);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(ct), output, errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        ct.ThrowIfCancellationRequested();
        var json = new JsonObject { ["stdout"] = await output, ["stderr"] = await errors, ["exitCode"] = process.ExitCode };
        if (process.ExitCode != 0)
        {
            json["error"] = "Python exited with code " + process.ExitCode + ".";
        }
        return json;
    }

    private static async Task<string> CaptureAsync(StreamReader reader, CancellationToken ct)
    {
        var output = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            var keep = Math.Min(count, OUTPUT_LIMIT - output.Length);
            output.Append(buffer, 0, keep);
            truncated |= keep != count;
        }
        return truncated ? output.Append("\n[output truncated]").ToString() : output.ToString();
    }

    private static JsonObject Failure(string description) => new() { ["stdout"] = "", ["stderr"] = "", ["exitCode"] = -1, ["error"] = description };
}
