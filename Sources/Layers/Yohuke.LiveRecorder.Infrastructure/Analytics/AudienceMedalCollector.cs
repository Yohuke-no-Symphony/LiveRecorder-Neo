using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AudienceMedalCollector(CurrentInstanceStorage instance, AudienceMedalCollectionService service,
    TimeProvider time, ILogger<AudienceMedalCollector> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await instance.WaitForReadyAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(3);
            try
            {
                delay = await service.TickAsync(ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Audience medal collection will retry ({ErrorType})", error.GetType().Name);
            }
            await Task.Delay(delay, time, ct);
        }
    }
}
