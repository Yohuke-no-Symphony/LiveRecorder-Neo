using System.Net;
using System.Net.Sockets;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class StandaloneSupervisor(string config, Action<string> progress) : IAsyncDisposable
{
    private readonly string root = Path.GetDirectoryName(config)!;
    private readonly BundledPrograms programs = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private LocalWorker[] workers = [];
    private StandaloneWorker[] observations = [];
    private FileStream? lease;
    private LocalMongo? mongo;
    private PortableDatabase? portable;
    private StandaloneWebServer? web;
    private StandaloneNetwork network = new();
    private StandaloneWorkerPreferences workerPreferences = new();
    private int port;
    private int controlPort;
    private bool active;
    private bool writes;
    private DateTime stableSince;
    private DateTime nextRestart;
    private int failures;
    private string? error;
    private Task? monitor;

    internal async Task<object?> ExecuteAsync(HostRequest request, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            switch (request.Command)
            {
                case "start":
                    if (active)
                    {
                        throw new InvalidOperationException("此实例已经启动。");
                    }
                    Open(request.Migration);
                    network = request.Network ?? StandaloneNetwork.Load(root);
                    if (request.WorkerPreferences is { } selection && StandaloneWorkerPreferences.NeedsInitialSelection(root))
                    {
                        selection.Save(root);
                        workerPreferences = selection;
                    }
                    else
                    {
                        workerPreferences = StandaloneWorkerPreferences.Load(root);
                    }
                    active = true;
                    monitor ??= MonitorAsync(lifetime.Token);
                    try
                    {
                        await StartServicesAsync(token);
                        StandaloneFiles.Save(StandaloneNetwork.FilePath(root), network);
                    }
                    catch
                    {
                        active = false;
                        await StopServicesAsync(false);
                        throw;
                    }
                    return await StatusAsync(token);
                case "status":
                    return await StatusAsync(token);
                case "session":
                    return await RequireWeb().GetSessionAsync(token);
                case "admin":
                    return await RequireWeb().GetAdminAsync(request.Reveal, request.Reset, token);
                case "python-directory":
                    return await RequireWeb().PythonWorkDirectoryAsync(request.Directory, token);
                case "activities":
                    return web is null ? Array.Empty<string>() : await web.GetActivitiesAsync(token);
                case "worker-enabled":
                    await SetWorkerEnabledAsync(FindWorker(request.Component),
                        request.WorkerEnabled ?? throw new ArgumentException("请指定是否启用 Worker。"), token);
                    return true;
                case "retry":
                    if (request.Component is "database" or "server")
                    {
                        await StopServicesAsync(true);
                        failures = 0;
                        active = true;
                        await StartServicesAsync(token);
                    }
                    else
                    {
                        var worker = FindWorker(request.Component);
                        if (!workerPreferences.IsEnabled(worker.Kind))
                        {
                            throw new InvalidOperationException("此 Worker 已停止，请先启动。");
                        }
                        await RetryWorkerAsync(RequireWeb(), worker, token);
                    }
                    return true;
                case "stop":
                    active = false;
                    await StopServicesAsync(true);
                    return true;
                default:
                    throw new InvalidDataException("未知的桌面宿主命令。");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private StandaloneWebServer RequireWeb() => web ?? throw new InvalidOperationException(error ?? "本机 Server 尚未就绪。");

    private LocalWorker FindWorker(string? kind) => workers.FirstOrDefault(worker => worker.Kind == kind)
        ?? throw new ArgumentException("未知的 Worker 类型。");

    private IEnumerable<LocalWorker> EnabledWorkers => workers.Where(worker => workerPreferences.IsEnabled(worker.Kind));

    private Task RetryWorkerAsync(StandaloneWebServer running, LocalWorker worker, CancellationToken token) =>
        worker.RetryAsync(() => running.PrepareWorkerAsync(worker.Kind, root, port, controlPort, token));

    private async Task SetWorkerEnabledAsync(LocalWorker worker, bool enabled, CancellationToken token)
    {
        if (workerPreferences.IsEnabled(worker.Kind) == enabled)
        {
            return;
        }

        var running = enabled ? RequireWeb() : null;
        var updated = workerPreferences.WithEnabled(worker.Kind, enabled);
        updated.Save(root);
        workerPreferences = updated;
        if (running is not null)
        {
            await RetryWorkerAsync(running, worker, token);
        }
        else
        {
            await worker.StopAsync();
        }
    }

    private void Open(Guid? migration)
    {
        if (lease is not null)
        {
            return;
        }
        var migrating = migration is { } id && StandaloneFiles.Read<MigrationJournal>(Path.Combine(root, StandaloneFiles.MIGRATION)) is { Publishing: true } journal
            && journal.Transaction == id && StandaloneFiles.Manifest(root).Id == journal.Instance;
        StandaloneFiles.CheckCandidate(root, migrating);
        lease = StandaloneFiles.Lock(root, StandaloneFiles.HOST_LOCK);
        StandaloneFiles.CheckCandidate(root, migrating);
        StandaloneFiles.SecureDirectory(root);
        if (!File.Exists(Path.Combine(root, StandaloneFiles.MARKER)))
        {
            StandaloneFiles.Save(Path.Combine(root, StandaloneFiles.MARKER), new InstanceManifest(1, Guid.NewGuid(), StandaloneFiles.Platform, root));
        }
        StandaloneFiles.SecureDirectory(Path.Combine(root, "standalone"));
        foreach (var name in new[] { "keys", "worker", "records", "cache", "bootstrap.json", "settings.json" })
        {
            StandaloneFiles.RejectLink(Path.Combine(root, name));
        }
        if (File.Exists(Path.Combine(root, "bootstrap.json")) &&
            (!File.Exists(config) || !Directory.Exists(Path.Combine(root, "keys")) || !Directory.EnumerateFiles(Path.Combine(root, "keys"), "*.xml").Any() ||
             (!File.Exists(Path.Combine(root, "database", "WiredTiger")) && !Directory.Exists(Path.Combine(root, "standalone", "database-conversion", "original")))))
        {
            throw new InvalidDataException("已有安装缺少设置、密钥或数据库文件，请选择完整目录。");
        }
        programs.ConfigureMedia();
    }

    private async Task StartServicesAsync(CancellationToken token)
    {
        if (!network.DynamicPort && network.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(network), "固定端口须介于 1 和 65535 之间。");
        }
        var manifest = StandaloneFiles.Manifest(root);
        var credentials = new DatabaseCredentials(root);
        portable = new PortableDatabase(root, programs, credentials, progress);
        await portable.PrepareAsync(manifest, token);
        WorkerCatalogs.Relocate(manifest.LastRoot, root);
        progress("正在启动实例专用的 MongoDB…");
        mongo = await LocalMongo.StartAsync(programs, credentials, Path.Combine(root, "database"), token);
        portable.BeginWrites();
        for (var attempt = 0; ; attempt++)
        {
            port = network.DynamicPort ? LocalPorts.Available(network.AllowLan) : network.Port;
            var control = LocalPorts.Available();
            if (control == port)
            {
                continue;
            }
            try
            {
                web = await StandaloneWebServer.StartAsync(config, mongo.Connection, port, network.AllowLan, control, progress, token);
                controlPort = control;
                break;
            }
            catch (Exception conflict) when (LocalPorts.InUse(conflict))
            {
                if (!network.DynamicPort || attempt >= 7)
                {
                    throw new IOException($"端口 {port} 无法绑定，请在网络设置中更改端口。", conflict);
                }
            }
        }
        writes = true;
        progress("正在检查本机 Worker 的启动设置…");
        workers = (await RequireWeb().GetWorkersAsync(token)).Select(item => new LocalWorker(item.Kind, root, programs)).ToArray();
        foreach (var worker in EnabledWorkers)
        {
            await worker.TickAsync();
        }
        StandaloneFiles.Save(Path.Combine(root, StandaloneFiles.MARKER), StandaloneFiles.Manifest(root) with { LastRoot = root });
        error = null;
        stableSince = DateTime.UtcNow;
    }

    private async Task<StandaloneStatus> StatusAsync(CancellationToken token)
    {
        if (web is not null && mongo is { Exited: false } && !web.IsStopping)
        {
            observations = await web.GetWorkersAsync(token);
        }
        var rows = workers.Select(worker =>
        {
            if (!workerPreferences.IsEnabled(worker.Kind))
            {
                return new StandaloneWorker(worker.Kind, "stopped", false, null, null, Enabled: false);
            }
            var row = observations.FirstOrDefault(item => item.Kind == worker.Kind);
            return new StandaloneWorker(worker.Kind, worker.State, worker.State == "running" && row?.Online == true,
                row?.LastSeenAtUtc, worker.Error ?? row?.Error);
        }).ToArray();
        var state = web is null || web.IsStopping || mongo is not { Exited: false } ? (active ? "failed" : "stopped")
            : rows.All(row => !row.Enabled || (row.Online && row.Error is null)) ? "ready" : "degraded";
        if (state == "ready" && portable is { AwaitingConfirmation: true })
        {
            await RequireWeb().GetSessionAsync(token);
            portable.Confirm();
        }
        return new StandaloneStatus(state, error, port, network, rows);
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                await gate.WaitAsync(token);
                try
                {
                    if (!active)
                    {
                        continue;
                    }
                    if (web is null || web.IsStopping || mongo is not { Exited: false })
                    {
                        if (web is not null || mongo is not null)
                        {
                            error = mongo is { Exited: true } ? "MongoDB 进程已退出。" : "Server 已停止。";
                            progress(error);
                            await StopServicesAsync(false);
                        }
                        if (failures < 4 && nextRestart <= DateTime.UtcNow)
                        {
                            failures++;
                            nextRestart = DateTime.UtcNow.AddSeconds(1 << failures);
                            progress($"正在重新启动本机服务（{failures}/4）…");
                            await StartServicesAsync(token);
                        }
                        continue;
                    }
                    if (DateTime.UtcNow - stableSince > TimeSpan.FromMinutes(1))
                    {
                        failures = 0;
                    }
                    foreach (var worker in EnabledWorkers)
                    {
                        await worker.TickAsync();
                    }
                }
                catch (Exception failure) when (!token.IsCancellationRequested)
                {
                    error = failure.Message;
                    progress(error);
                    await StopServicesAsync(false);
                }
                finally
                {
                    gate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task StopServicesAsync(bool backup)
    {
        try
        {
            await Task.WhenAll(workers.Select(worker => worker.StopAsync()));
        }
        finally
        {
            try
            {
                var stoppingWeb = web;
                web = null;
                if (stoppingWeb is not null)
                {
                    await stoppingWeb.DisposeAsync();
                }
                if (backup && writes && mongo is { Exited: false })
                {
                    await portable!.BackupAsync(mongo, CancellationToken.None);
                }
            }
            finally
            {
                writes = false;
                observations = [];
                var stoppingMongo = mongo;
                mongo = null;
                if (stoppingMongo is not null)
                {
                    await stoppingMongo.DisposeAsync();
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        try
        {
            if (monitor is not null)
            {
                await monitor;
            }
        }
        finally
        {
            try
            {
                await StopServicesAsync(true);
            }
            finally
            {
                lease?.Dispose();
                lifetime.Dispose();
                gate.Dispose();
            }
        }
    }
}
