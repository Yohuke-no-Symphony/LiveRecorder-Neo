using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>按照平台资料采集策略生成和恢复后台批次。</summary>
public sealed class PlatformCollector(CurrentInstanceStorage instance, PlatformCollectionService collection, IMongoContext context,
    TimeProvider time, ILogger<PlatformCollector> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await instance.WaitForReadyAsync(stoppingToken);
        var initialized = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!initialized)
                {
                    await LegacyPlatformCollectionTargets.InitializeAsync(context, stoppingToken);
                    initialized = true;
                }
                await collection.TickAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Platform collection scheduling will retry ({ErrorType})", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(30), time, stoppingToken);
        }
    }
}
