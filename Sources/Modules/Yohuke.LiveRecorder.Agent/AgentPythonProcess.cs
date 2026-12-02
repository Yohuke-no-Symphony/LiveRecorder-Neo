using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Yohuke.LiveRecorder.Agent;

internal static class AgentPythonProcess
{
    private const int OUTPUT_LIMIT = 32768;
    private const int TIMEOUT_SECONDS = 120;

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
            directory = Path.GetFullPath(directory);
            script = Path.GetFullPath(script);
            var relative = Path.GetRelativePath(directory, script);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return Failure("The script must be inside the conversation workspace.");
            }
            var start = CreateStartInfo(interpreter, directory, script);
            return await ExecuteAsync(start, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failure("Python execution timed out.");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return Failure("Cannot run Python: " + error.Message);
        }
    }

    private static ProcessStartInfo CreateStartInfo(string interpreter, string directory, string script)
    {
        var start = new ProcessStartInfo(interpreter)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            RedirectStandardInput = true,
            ArgumentList = { "-I", "-B", "-X", "utf8", script }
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
        start.Environment["HOME"] = directory;
        start.Environment["TEMP"] = directory;
        start.Environment["TMP"] = directory;
        start.Environment["TMPDIR"] = directory;
        start.Environment["MPLCONFIGDIR"] = Path.Combine(directory, ".matplotlib");
        start.Environment["MPLBACKEND"] = "Agg";
        return start;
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
