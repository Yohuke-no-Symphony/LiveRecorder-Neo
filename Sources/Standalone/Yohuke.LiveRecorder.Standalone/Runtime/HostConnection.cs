using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class HostConnection : IAsyncDisposable
{
    private readonly Process process;
    private readonly Task drain;
    private readonly Action<string> progress;
    private readonly Lock errorGate = new();
    private string lastError = "";
    private long sequence;
    private bool stopped;
    internal bool Exited => process.HasExited;

    internal HostConnection(string programs, string config, Action<string> progress)
    {
        this.progress = progress;
        var directory = Path.Combine(programs, "server");
        var executable = StandaloneFiles.Binary(Path.Combine(directory, "Yohuke.LiveRecorder.Standalone.ServerHost"));
        if (!File.Exists(executable))
        {
#if DEBUG
            throw new FileNotFoundException("调试输出缺少 Server 宿主。请在仓库根目录运行 pwsh ./debug-build.ps1。", executable);
#else
            throw new FileNotFoundException("未找到桌面 Server 宿主，请使用完整的桌面安装包。", executable);
#endif
        }
        var pipeEncoding = new UTF8Encoding(false);
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = pipeEncoding, StandardOutputEncoding = pipeEncoding, StandardErrorEncoding = pipeEncoding
        };
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(config);
        process = Process.Start(start) ?? throw new IOException("无法启动桌面 Server 宿主。");
        process.StandardInput.AutoFlush = true;
        drain = DrainAsync();
    }

    private async Task DrainAsync()
    {
        while (await process.StandardError.ReadLineAsync() is { } line)
        {
            lock (errorGate)
            {
                lastError = line.Length <= 500 ? line : line[..500];
            }
        }
    }

    internal async Task<T> CallAsync<T>(string command, StandaloneNetwork? network = null, string? component = null, bool reveal = false,
        bool reset = false, Guid? migration = null, string? directory = null,
        StandaloneWorkerPreferences? workerPreferences = null, bool? workerEnabled = null)
    {
        var id = ++sequence;
        var request = new HostRequest(id, command, network, component, reveal, reset, migration, directory, workerPreferences, workerEnabled);
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, StandaloneFiles.Json));
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            var reply = JsonSerializer.Deserialize<HostReply>(line, StandaloneFiles.Json) ?? throw new InvalidDataException("宿主响应无效。");
            if (reply.Progress is not null)
            {
                progress(reply.Progress);
                continue;
            }
            if (reply.Id != id)
            {
                throw new InvalidDataException("宿主响应序号异常。");
            }
            if (command == "stop")
            {
                stopped = true;
            }
            if (reply.Error is not null)
            {
                throw new InvalidOperationException(reply.Error);
            }
            return reply.Value!.Value.Deserialize<T>(StandaloneFiles.Json)!;
        }
        lock (errorGate)
        {
            throw new IOException("桌面宿主已退出。" + lastError);
        }
    }

    public async ValueTask DisposeAsync()
    {
        var id = process.Id;
        try
        {
            if (!process.HasExited)
            {
                process.StandardInput.Close();
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(stopped ? 45 : 120));
                }
                catch (TimeoutException)
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                    await process.WaitForExitAsync();
                }
            }
            ProcessGroup.Terminate(id);
            await drain;
        }
        finally
        {
            process.Dispose();
        }
    }
}
