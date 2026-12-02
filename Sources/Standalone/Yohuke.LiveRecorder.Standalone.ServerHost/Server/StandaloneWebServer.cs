using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Server;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class StandaloneWebServer : IAsyncDisposable
{
    private readonly WebApplication application;
    private readonly StandaloneAdministrator administrator;
    private readonly StandaloneWorkers workers;

    public bool IsStopping => application.Lifetime.ApplicationStopping.IsCancellationRequested;

    private StandaloneWebServer(WebApplication application, ManagedIdentityStore identities)
    {
        this.application = application;
        administrator = new(application.Services, identities);
        workers = new(application.Services, identities);
    }

    /// <summary>初始化或恢复指定目录，启动同一主站并为本机节点准备经过验证的配置。</summary>
    public static async Task<StandaloneWebServer> StartAsync(string configFile, string mongoConnection, int webPort, bool allowLan,
        int controlPort, Action<string> progress, CancellationToken cancellationToken)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(configFile))!;
        var records = Path.Combine(root, "records");
        var paths = new AppPaths(root, records);
        foreach (var path in new[] { root, configFile, records, paths.KeysDirectory, paths.CacheDirectory, paths.BootstrapFile,
                     paths.InstallationTokenFile, Path.Combine(root, "standalone"), Path.Combine(root, "worker") })
        {
            StandaloneFiles.RejectLink(path);
        }
        if (Directory.Exists(paths.KeysDirectory))
        {
            foreach (var key in Directory.EnumerateFiles(paths.KeysDirectory, "*.xml"))
            {
                StandaloneFiles.RejectLink(key);
            }
        }
        var config = new StartupConfigurationStore(configFile);
        if (!config.IsConfigured)
        {
            await config.SaveAsync(".", "records", cancellationToken);
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(config.ResolvedDataDirectory), root, comparison)
            || !string.Equals(Path.TrimEndingDirectorySeparator(config.ResolvedRecordsDirectory), records, comparison))
        {
            throw new InvalidDataException("桌面安装的数据或录像目录配置与所选目录不匹配。");
        }
        paths.EnsureDirectories();
        var provider = new InstanceStorageFactory(portableKeys: true).CreateProvider(paths, writable: true);
        var identities = await ManagedIdentityStore.OpenAsync(paths, provider, cancellationToken);
        if (File.Exists(paths.BootstrapFile))
        {
            var bootstrap = new BootstrapStore(paths, new DataProtectionSecretProtector(provider));
            var saved = bootstrap.Current ?? throw new InvalidDataException("安装信息无效。");
            if (saved.DatabaseName != LocalMongo.DATABASE)
            {
                throw new InvalidDataException("数据库名称与此桌面安装不匹配。");
            }
            if (saved.MongoConnectionString != mongoConnection)
            {
                await bootstrap.SaveAsync(new BootstrapConfiguration
                {
                    Installed = saved.Installed, Mode = saved.Mode, DatabaseName = saved.DatabaseName, MongoConnectionString = mongoConnection
                }, cancellationToken);
            }
        }
        var address = allowLan ? "0.0.0.0" : "127.0.0.1";
        var app = ServerStartup.CreateApplication([
            "--config", configFile, "--urls", $"http://{address}:{webPort}", "--contentRoot", AppContext.BaseDirectory,
            "--TranscodingControl:Enabled", "true", "--TranscodingControl:UseTls", "false", "--TranscodingControl:ListenAddress", "127.0.0.1",
            "--TranscodingControl:Port", controlPort.ToString(CultureInfo.InvariantCulture)
        ], managedPortableStorage: true);
        var host = new StandaloneWebServer(app, identities);
        try
        {
            var instance = app.Services.GetRequiredService<CurrentInstanceStorage>();
            if (!instance.IsInstalled)
            {
                progress("正在创建管理员并初始化数据库…");
                var request = new InstallRequest(instance.Current.Bootstrap.InstallationToken, identities.State.Email, identities.State.Password,
                    "Administrator", mongoConnection, LocalMongo.DATABASE, ".", "records", FfmpegPath: "ffmpeg", FfprobePath: "ffprobe");
                await app.Services.GetRequiredService<IInstallationService>().InstallAsync(request, cancellationToken);
            }
            progress("正在启动主站并检查数据库版本…");
            await app.StartAsync(cancellationToken);
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, app.Lifetime.ApplicationStopping);
            await instance.WaitForReadyAsync(ready.Token);
            await host.administrator.BindAsync(ready.Token);
            progress("正在配置本机 Worker…");
            await host.workers.PrepareAsync(root, webPort, controlPort, ready.Token);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>为受管的本机管理员签发与 Web 登录一致的会话 Cookie。</summary>
    public Task<string> GetSessionAsync(CancellationToken cancellationToken) => administrator.GetSessionAsync(cancellationToken);

    /// <summary>读取或重置此安装创建的管理员凭据。</summary>
    public Task<StandaloneAdmin> GetAdminAsync(bool reveal, bool reset, CancellationToken cancellationToken) =>
        administrator.GetAsync(reveal, reset, cancellationToken);

    /// <summary>读取此安装中五种节点的实时控制连接和任务状态。</summary>
    public Task<StandaloneWorker[]> GetWorkersAsync(CancellationToken cancellationToken) => workers.GetAsync(cancellationToken);

    internal Task<string> PythonWorkDirectoryAsync(string? directory, CancellationToken token) => workers.PythonWorkDirectoryAsync(directory, token);

    internal Task PrepareWorkerAsync(string kind, string root, int webPort, int controlPort, CancellationToken token) =>
        workers.PrepareAsync(root, webPort, controlPort, token, kind);

    /// <summary>列出当前仍在录制、补传或执行的任务。</summary>
    public Task<string[]> GetActivitiesAsync(CancellationToken cancellationToken) => workers.GetActivitiesAsync(cancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await application.StopAsync();
        }
        finally
        {
            await application.DisposeAsync();
        }
    }
}
