using System.Diagnostics;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class OwnedProcess : IAsyncDisposable
{
    private readonly Process process;
    private readonly Task output;
    private readonly Task errors;
    internal bool Exited => process.HasExited;
    internal int ExitCode => process.ExitCode;

    internal OwnedProcess(string executable, IEnumerable<string> arguments, string directory, Action<string>? line = null, bool worker = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = directory
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        if (worker)
        {
            start.Environment["YLR_STANDALONE_PARENT_PIPE"] = "1";
        }
        process = Process.Start(start) ?? throw new IOException($"启动 {Path.GetFileName(executable)} 失败。");
        output = DrainAsync(process.StandardOutput, line);
        errors = DrainAsync(process.StandardError, line);
    }

    private static async Task DrainAsync(StreamReader reader, Action<string>? line)
    {
        while (await reader.ReadLineAsync() is { } value)
        {
            line?.Invoke(value);
        }
    }

    internal Task WaitAsync(CancellationToken token) => process.WaitForExitAsync(token);

    internal async Task StopAsync()
    {
        if (!process.HasExited)
        {
            process.StandardInput.Close();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
                await KillAsync();
            }
        }
    }

    private async Task KillAsync()
    {
        if (!process.HasExited)
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }
        }
        await process.WaitForExitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await KillAsync();
            await Task.WhenAll(output, errors);
        }
        finally
        {
            process.Dispose();
        }
    }
}
