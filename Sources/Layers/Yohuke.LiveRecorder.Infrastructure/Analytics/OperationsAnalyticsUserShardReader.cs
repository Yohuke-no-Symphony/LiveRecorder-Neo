using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsUserShardReader
{
    internal static async IAsyncEnumerable<OperationsAnalyticsUserDetail> ReadAsync(string path, OperationsAnalyticsReport report,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var roomIds = report.Query.RoomIds.ToHashSet(StringComparer.Ordinal);
        var knownUids = new HashSet<long>();
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("users/", StringComparison.Ordinal) &&
                     entry.FullName.EndsWith(".json", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var content = entry.Open();
            await foreach (var artifact in JsonSerializer.DeserializeAsyncEnumerable<OperationsAnalyticsUserArtifact>(content,
                               WorkerProtocol.JsonOptions, cancellationToken: cancellationToken))
            {
                if (artifact?.Detail is not { Rooms.Length: > 0, Metrics: not null } user ||
                    !long.TryParse(user.Uid, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
                    uid.ToString(CultureInfo.InvariantCulture) != user.Uid || !knownUids.Add(uid) ||
                    user.Rooms.Any(room => room is null || room.Metrics is null || !roomIds.Contains(room.RoomId)) ||
                    user.Rooms.DistinctBy(room => room.RoomId, StringComparer.Ordinal).Count() != user.Rooms.Length)
                {
                    throw new InvalidDataException("The report contains an invalid user shard.");
                }
                yield return user;
            }
        }
        if (knownUids.Count != report.Totals.InteractionUsers)
        {
            throw new InvalidDataException("The report user bucket count does not match the published summary.");
        }
    }
}
