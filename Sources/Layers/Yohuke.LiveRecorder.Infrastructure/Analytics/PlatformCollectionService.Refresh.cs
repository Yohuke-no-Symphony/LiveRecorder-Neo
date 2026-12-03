using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class PlatformCollectionService
{
    /// <summary>按当前已保存的策略为启用主播安排指定类型或全部类型的采集。</summary>
    public async Task<PlatformCollectionRefreshResult> RefreshAllAsync(CancellationToken ct, TaskProvenance? provenance = null,
        string? requestedKind = null)
    {
        var selected = requestedKind is null ? null : NormalizeKind(requestedKind);
        if (selected == VIDEO_STATISTICS)
        {
            throw Invalid();
        }
        var requestedAt = Now;
        await using var command = await CommandLockAsync(ct);
        var policy = await PolicyAsync(ct);
        var kinds = new[] { FOLLOWERS, "Medals", "Guards", VIDEO_DIRECTORY }
            .Where(kind => (selected is null || kind == selected) && KindEnabled(policy, kind)).ToArray();
        if (kinds.Length == 0)
        {
            return new(0, 0);
        }
        if (kinds.Contains(FOLLOWERS) || kinds.Contains(VIDEO_DIRECTORY))
        {
            await EnsureIndexesAsync(ct);
        }

        var queued = 0;
        var skipped = 0;
        using var cursor = await Streamers.Find(row => row.DataCollectionEnabled == true).SortBy(row => row.Id).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var streamer in cursor.Current)
            {
                if (streamer.Uid <= 0)
                {
                    skipped += kinds.Length;
                    continue;
                }
                foreach (var kind in kinds)
                {
                    var scheduled = kind switch
                    {
                        "Medals" => (await medals.QueueStreamerUnderLockAsync(streamer.Id, policy, requestedAt, ct, provenance?.InitiatorUserId)).Queued,
                        "Guards" => (await guards.QueueStreamerUnderLockAsync(streamer, requestedAt, ct, provenance)).Queued,
                        _ => (await QueueJobAsync(streamer, kind, policy, ct, provenance, requestedAt)).Queued
                    };
                    if (scheduled)
                    {
                        queued++;
                    }
                    else
                    {
                        skipped++;
                    }
                }
            }
        }
        return new(queued, skipped);
    }
}
