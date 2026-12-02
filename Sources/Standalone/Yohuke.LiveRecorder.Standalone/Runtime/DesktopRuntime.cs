using System.Net;
using System.Text.Json;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class DesktopRuntime : IAsyncDisposable
{
#if DEBUG
    private const string PREFERENCE_FOLDER = "Standalone.Debug";
#else
    private const string PREFERENCE_FOLDER = "Standalone";
#endif
    internal static string DefaultPreferences => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yohuke.LiveRecorder", PREFERENCE_FOLDER);
    private readonly string preferences;
    private readonly string programs;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private HostConnection? host;
    private FileStream? lease;
    private Task? watchdog;
    private StandaloneStatus? lastStatus;
    private bool shouldRun;
    private int failures;
    private DateTime nextRestart;
    private DateTime started;
    internal event Action<string>? Progress;
    internal string? ConfigFile { get; private set; }
    internal static string? LastConfig => Location(DefaultPreferences)?.Config;
    internal string? PreviousCopy => Location(preferences) is { } location && location.Config == ConfigFile ? location.OldRoot : null;
    internal static string? ParseConfig(string[] args) => StandaloneFiles.ParseConfig(args);

    internal DesktopRuntime() : this(AppContext.BaseDirectory, DefaultPreferences)
    {
    }

    internal DesktopRuntime(string programs, string preferences)
    {
        this.programs = programs;
        this.preferences = preferences;
    }

    private static DesktopLocation? Location(string directory)
    {
        var file = Path.Combine(directory, "active.json");
        try
        {
            return File.Exists(file) ? StandaloneFiles.Read<DesktopLocation>(file) : null;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Remember(DesktopLocation location)
    {
        StandaloneFiles.SecureDirectory(preferences);
        StandaloneFiles.Save(Path.Combine(preferences, "active.json"), location);
    }

    internal async Task<StandaloneStatus> StartAsync(string configFile, StandaloneNetwork? network = null, StandaloneWorkerPreferences? workerPreferences = null)
    {
        await gate.WaitAsync();
        try
        {
            return await StartLockedAsync(configFile, network, workerPreferences);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<StandaloneStatus> StartLockedAsync(string configFile, StandaloneNetwork? network, StandaloneWorkerPreferences? workerPreferences = null)
    {
        var config = StandaloneFiles.ConfigPath(configFile);
        var directory = Path.GetDirectoryName(config)!;
        StandaloneFiles.CheckCandidate(directory);
        await CloseHostAsync();
        lease?.Dispose();
        lease = null;
        shouldRun = false;
        ConfigFile = config;
        lease = StandaloneFiles.Lock(directory, StandaloneFiles.DESKTOP_LOCK);
        try
        {
            StandaloneFiles.CheckCandidate(directory);
            var status = await LaunchAsync(config, network, workerPreferences: workerPreferences);
            if (Location(preferences)?.Config != config)
            {
                Remember(new DesktopLocation(config));
            }
            shouldRun = true;
            failures = 0;
            watchdog ??= WatchAsync(lifetime.Token);
            return status;
        }
        catch
        {
            try
            {
                await CloseHostAsync();
            }
            finally
            {
                lease.Dispose();
                lease = null;
            }
            throw;
        }
    }

    private async Task<StandaloneStatus> LaunchAsync(string config, StandaloneNetwork? network, Guid? migration = null,
        StandaloneWorkerPreferences? workerPreferences = null)
    {
        host = new HostConnection(programs, config, message => Progress?.Invoke(message));
        try
        {
            lastStatus = await host.CallAsync<StandaloneStatus>("start", network, migration: migration, workerPreferences: workerPreferences);
            started = DateTime.UtcNow;
            return lastStatus;
        }
        catch
        {
            await host.DisposeAsync();
            host = null;
            throw;
        }
    }

    private async Task CloseHostAsync()
    {
        if (host is null)
        {
            return;
        }
        var previous = host;
        host = null;
        try
        {
            if (!previous.Exited)
            {
                await previous.CallAsync<bool>("stop");
            }
        }
        finally
        {
            await previous.DisposeAsync();
        }
    }

    internal async Task<StandaloneStatus> StatusAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (host is { Exited: false })
            {
                lastStatus = await host.CallAsync<StandaloneStatus>("status");
            }
            else if (lastStatus is not null)
            {
                lastStatus = lastStatus with { State = shouldRun ? "failed" : "stopped", Error = shouldRun ? "桌面宿主已退出。" : null };
            }
            return lastStatus ?? new StandaloneStatus("stopped", null, 0, new StandaloneNetwork(), []);
        }
        finally
        {
            gate.Release();
        }
    }

    internal Task<string> SessionAsync() => CallAsync<string>("session");
    internal Task<StandaloneAdmin> AdminAsync(bool reveal = false, bool reset = false) => CallAsync<StandaloneAdmin>("admin", reveal: reveal, reset: reset);
    internal Task<string> PythonWorkDirectoryAsync(string? directory = null) => CallAsync<string>("python-directory", directory: directory);
    internal Task<string[]> ActivitiesAsync() => CallAsync<string[]>("activities");
    internal Task SetWorkerEnabledAsync(string kind, bool enabled) => CallAsync<bool>("worker-enabled", kind, workerEnabled: enabled);

    private async Task<T> CallAsync<T>(string command, string? component = null, bool reveal = false, bool reset = false,
        string? directory = null, bool? workerEnabled = null)
    {
        await gate.WaitAsync();
        try
        {
            var connected = host ?? throw new InvalidOperationException("请先启动本机实例。");
            return await connected.CallAsync<T>(command, component: component, reveal: reveal, reset: reset, directory: directory, workerEnabled: workerEnabled);
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task RetryAsync(string component)
    {
        if (component is "server" or "database" && host is not { Exited: false })
        {
            await StartAsync(ConfigFile ?? throw new InvalidOperationException("请选择数据目录。"), lastStatus?.Network);
            return;
        }
        await CallAsync<bool>("retry", component);
    }

    internal async Task<StandaloneStatus> ChangeNetworkAsync(StandaloneNetwork network)
    {
        await gate.WaitAsync();
        try
        {
            var config = ConfigFile ?? throw new InvalidOperationException("请选择数据目录。");
            if (lease is null)
            {
                return await StartLockedAsync(config, network);
            }
            var previous = lastStatus?.Network;
            await CloseHostAsync();
            try
            {
                return await LaunchAsync(config, network);
            }
            catch when (previous is not null)
            {
                await LaunchAsync(config, previous);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task<StandaloneStatus> SwitchAsync(string configFile)
    {
        await gate.WaitAsync();
        try
        {
            var sourceConfig = ConfigFile ?? throw new InvalidOperationException("请先选择原安装。");
            var source = Path.GetDirectoryName(sourceConfig)!;
            var config = StandaloneFiles.ConfigPath(configFile);
            var target = Path.GetDirectoryName(config)!;
            DirectoryTransfer.RejectOverlap(source, target);
            var journal = Path.Combine(target, StandaloneFiles.MIGRATION);
            var resume = File.Exists(journal);
            if (!resume)
            {
                StandaloneFiles.CheckCandidate(target);
            }
            var migrate = resume || !File.Exists(Path.Combine(target, StandaloneFiles.MARKER));
            FileStream? targetLock = StandaloneFiles.Lock(target, StandaloneFiles.DESKTOP_LOCK);
            try
            {
                using (StandaloneFiles.Lock(target, StandaloneFiles.HOST_LOCK))
                {
                    if (migrate && !resume)
                    {
                        await Task.Run(() => DirectoryTransfer.CheckSpace(source, target));
                    }
                }
                Progress?.Invoke(migrate ? "正在停止原实例并准备迁移…" : "正在切换桌面安装…");
                await CloseHostAsync();
                var receipt = Array.Empty<CopiedFile>();
                MigrationJournal? completed = null;
                try
                {
                    if (migrate)
                    {
                        using var sourceHostLock = StandaloneFiles.Lock(source, StandaloneFiles.HOST_LOCK);
                        using var targetHostLock = StandaloneFiles.Lock(target, StandaloneFiles.HOST_LOCK);
                        receipt = await Task.Run(() => DirectoryTransfer.CopyAsync(source, target, text => Progress?.Invoke(text)));
                        completed = StandaloneFiles.Read<MigrationJournal>(journal);
                    }
                    var status = await LaunchAsync(config, null, completed?.Transaction);
                    await VerifyAsync();
                    var location = new DesktopLocation(config);
                    if (migrate)
                    {
                        var receiptName = Guid.NewGuid().ToString("N") + ".json";
                        StandaloneFiles.Save(Path.Combine(preferences, receiptName), receipt);
                        location = location with { OldRoot = source, Receipt = receiptName };
                        File.Delete(journal);
                    }
                    Remember(location);
                    lease?.Dispose();
                    lease = targetLock;
                    targetLock = null;
                    ConfigFile = config;
                    shouldRun = true;
                    failures = 0;
                    return lastStatus ?? status;
                }
                catch
                {
                    try
                    {
                        await CloseHostAsync();
                    }
                    finally
                    {
                        if (completed is not null)
                        {
                            StandaloneFiles.Save(journal, completed);
                        }
                        await LaunchAsync(sourceConfig, null);
                    }
                    throw;
                }
            }
            finally
            {
                targetLock?.Dispose();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task VerifyAsync()
    {
        var connection = host!;
        Progress?.Invoke("正在验证新位置的管理员会话和已启用的 Worker…");
        var session = await connection.CallAsync<string>("session");
        var uri = new Uri($"http://127.0.0.1:{lastStatus!.WebPort}");
        using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        handler.CookieContainer.Add(uri, new Cookie("lr.session", session));
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        await using var stream = await client.GetStreamAsync(new Uri(uri, "/api/auth/me"));
        using var me = await JsonDocument.ParseAsync(stream);
        if (me.RootElement.GetProperty("user").ValueKind != JsonValueKind.Object)
        {
            throw new IOException("新位置的管理员登录验证失败。");
        }
        var deadline = DateTime.UtcNow.AddMinutes(2);
        do
        {
            lastStatus = await connection.CallAsync<StandaloneStatus>("status");
            if (lastStatus.State == "ready")
            {
                return;
            }
            if (lastStatus.Workers.Any(item => item.Enabled && item.State == "failed"))
            {
                break;
            }
            await Task.Delay(500);
        } while (DateTime.UtcNow < deadline);
        throw new IOException("新位置的本机服务或已启用的 Worker 尚未就绪，正在恢复原安装。");
    }

    internal async Task CleanPreviousAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (Location(preferences) is not { OldRoot: { } root, Receipt: { } receipt } location || location.Config != ConfigFile
                || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(receipt), "N", out _) || Path.GetFileName(receipt) != receipt)
            {
                throw new InvalidOperationException("没有可清理的迁移副本。");
            }
            DirectoryTransfer.RejectOverlap(Path.GetDirectoryName(location.Config)!, root);
            using var desktopLock = StandaloneFiles.Lock(root, StandaloneFiles.DESKTOP_LOCK);
            using var hostLock = StandaloneFiles.Lock(root, StandaloneFiles.HOST_LOCK);
            var path = Path.Combine(preferences, receipt);
            await DirectoryTransfer.CleanAsync(root, StandaloneFiles.Read<CopiedFile[]>(path));
            Remember(new DesktopLocation(location.Config));
            File.Delete(path);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task WatchAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                await gate.WaitAsync(token);
                try
                {
                    if (!shouldRun || ConfigFile is null)
                    {
                        continue;
                    }
                    if (host is { Exited: false })
                    {
                        if (DateTime.UtcNow - started > TimeSpan.FromMinutes(1))
                        {
                            failures = 0;
                        }
                        continue;
                    }
                    if (failures >= 4 || DateTime.UtcNow < nextRestart)
                    {
                        continue;
                    }
                    failures++;
                    nextRestart = DateTime.UtcNow.AddSeconds(1 << failures);
                    Progress?.Invoke($"桌面宿主意外退出，正在重启（{failures}/4）…");
                    await CloseHostAsync();
                    await LaunchAsync(ConfigFile, lastStatus?.Network);
                }
                catch (Exception failure)
                {
                    Progress?.Invoke(failure.Message);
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

    internal async Task StopAsync()
    {
        await gate.WaitAsync();
        try
        {
            shouldRun = false;
            await CloseHostAsync();
        }
        finally
        {
            lease?.Dispose();
            lease = null;
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        if (watchdog is not null)
        {
            await watchdog;
        }
        try
        {
            await StopAsync();
        }
        finally
        {
            lifetime.Dispose();
            gate.Dispose();
        }
    }
}
