using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

/// <summary>以普通 Worker 相同的锁、配置投影和同步版本写入桌面托管的节点。</summary>
public static class ManagedWorkerSettings
{
    /// <summary>将节点连接到本机 HTTP 和控制端口，并记录服务端已接受的配置。</summary>
    public static async Task WriteAsync(string path, string kind, string id, string secret, int webPort, int controlPort,
        WorkerConfiguration configuration, int revision, CancellationToken cancellationToken)
    {
        using var store = new WorkerSettingsStore(path, kind);
        var connection = new WorkerConnectionOptions
        {
            ApiBaseUrl = $"http://127.0.0.1:{webPort}", ControlHost = "127.0.0.1", ControlPort = controlPort,
            ControlUseTls = false, WorkerId = id, Secret = secret
        };
        connection.Validate();
        WorkerConfigurationValidation.Validate(configuration, kind);
        var settings = WorkerSettingsSynchronization.Accept(new() { Worker = connection }, configuration, revision, kind);
        await store.SaveAsync(settings, cancellationToken);
    }
}
