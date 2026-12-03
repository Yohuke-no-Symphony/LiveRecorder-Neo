using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class AudienceGuardCollector(CurrentInstanceStorage instance, AudienceGuardCollectionService service,
    TimeProvider time, ILogger<AudienceGuardCollector> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await instance.WaitForReadyAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await service.TickAsync(ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Guard roster collection will retry ({ErrorType})", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(30), time, ct);
        }
    }
}
