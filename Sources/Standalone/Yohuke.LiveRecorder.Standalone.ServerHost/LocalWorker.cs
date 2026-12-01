namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class LocalWorker(string kind, string root, BundledPrograms programs)
{
    private OwnedProcess? process;
    private int failures;
    private DateTime nextAttempt;
    private DateTime started;
    internal string Kind => kind;
    internal string State { get; private set; } = "stopped";
    internal string? Error { get; private set; }

    internal async Task TickAsync()
    {
        if (process is { Exited: true })
        {
            Fail($"进程退出，退出码 {process.ExitCode}。");
            await process.DisposeAsync();
            process = null;
        }
        if (process is not null)
        {
            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(1))
            {
                failures = 0;
            }
            return;
        }
        if (failures >= 4 || DateTime.UtcNow < nextAttempt)
        {
            return;
        }
        try
        {
            var directory = Path.Combine(root, "worker", kind);
            process = new OwnedProcess(programs.Worker(kind), ["run", "--config", Path.Combine(directory, "settings.json")], directory, worker: true);
            started = DateTime.UtcNow;
            State = "running";
            Error = null;
        }
        catch (Exception error)
        {
            Fail(error.Message);
        }
    }

    private void Fail(string message)
    {
        failures++;
        Error = message;
        State = failures >= 4 ? "failed" : "backoff";
        nextAttempt = DateTime.UtcNow.AddSeconds(1 << Math.Min(failures - 1, 3));
    }

    internal async Task RetryAsync(Func<Task> prepare)
    {
        await StopAsync();
        try
        {
            await prepare();
        }
        catch (Exception error)
        {
            failures = 4;
            State = "failed";
            Error = error.Message;
            throw;
        }
        failures = 0;
        nextAttempt = DateTime.MinValue;
        await TickAsync();
    }

    internal async Task StopAsync()
    {
        if (process is not null)
        {
            try
            {
                await process.StopAsync();
            }
            finally
            {
                await process.DisposeAsync();
                process = null;
            }
        }
        State = "stopped";
    }
}
