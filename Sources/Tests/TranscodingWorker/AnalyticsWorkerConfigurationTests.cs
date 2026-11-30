using System.Text.Json;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Xunit;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Tests;

/// <summary>验证分析节点的公开配置和本地设置使用相同的资源字段。</summary>
public sealed class AnalyticsWorkerConfigurationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "analytics-worker-settings", Guid.NewGuid().ToString("N"));

    /// <summary>分析节点用 MaxConcurrentJobs 回读配置并映射通用控制协议。</summary>
    [Fact]
    public async Task AnalyticsSettingsRoundTripPreservesIndependentResourceFields()
    {
        var path = Path.Combine(directory, "settings.json");
        var expected = new AnalyticsWorkerConfiguration
        {
            TempDirectory = directory,
            MaxConcurrentJobs = 3,
            MinimumFreeBytes = 0,
            DownloadBytesPerSecond = 12345,
            UploadBytesPerSecond = 54321
        };
        var configuration = WorkerConfigurationProjection.ToLegacy(expected) with { FfmpegPath = "", FfprobePath = "" };
        WorkerConfigurationValidation.Validate(configuration, "Analytics");
        var projected = WorkerConfigurationProjection.Project(configuration, "Analytics");
        Assert.Equal(new[] { "downloadBytesPerSecond", "maxCacheBytes", "maxConcurrentJobs", "minimumFreeBytes", "tempDirectory", "uploadBytesPerSecond" },
            projected.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(expected, WorkerConfigurationProjection.ToAnalytics(WorkerConfigurationProjection.Read(projected, "Analytics")));

        using (var store = new WorkerSettingsStore(path, "Analytics"))
        {
            await store.SaveAsync(new() { Configuration = configuration }, CancellationToken.None);
            using var local = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.Equal(3, local.RootElement.GetProperty("Configuration").GetProperty("MaxConcurrentJobs").GetInt32());
        }
        using var reloaded = new WorkerSettingsStore(path, "Analytics");
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.Equal(expected, WorkerConfigurationProjection.ToAnalytics(reloaded.Current.Configuration));
    }

    /// <summary>仅有节点连接信息的设置文件采用一个作业的并发默认值。</summary>
    [Fact]
    public async Task ConnectionOnlySettingsUseAnalyticsDefaults()
    {
        using var store = new WorkerSettingsStore(Path.Combine(directory, "settings.json"), "Analytics");
        await File.WriteAllTextAsync(store.Path, "{\"Worker\":{\"WorkerId\":\"analytics-worker\",\"Secret\":\"test-only\"}}");

        await store.LoadAsync(CancellationToken.None);

        Assert.Equal(1, store.Current.Configuration.MaxConcurrentEncodes);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
