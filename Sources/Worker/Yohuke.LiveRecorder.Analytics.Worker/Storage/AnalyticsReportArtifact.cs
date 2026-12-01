using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Storage;

internal static class AnalyticsReportArtifact
{
    private const int COMBINATION_PAGE_SIZE = 50;
    private const int USER_BUCKETS = 256;

    internal static async Task WriteAsync(OperationsAnalyticsReportData data, string path, AnalyticsJobWorkspace directory,
        CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
        using var limited = new AnalyticsOutputStream(output, directory);
        using (var archive = new ZipArchive(limited, ZipArchiveMode.Create, leaveOpen: true))
        {
            await WriteEntryAsync(archive, "summary.json", data.Report, cancellationToken);
            await WriteEntryAsync(archive, "evidence.json", data.Evidence, cancellationToken);
            await WriteEntryAsync(archive, "activity-evidence.json", data.ActivitySamples, cancellationToken);
            var page = 1;
            foreach (var combinations in data.Combinations.Chunk(COMBINATION_PAGE_SIZE))
            {
                await WriteEntryAsync(archive, "combinations/" + page.ToString(CultureInfo.InvariantCulture) + ".json", combinations, cancellationToken);
                page++;
            }
            foreach (var users in data.Users.GroupBy(user => ulong.Parse(user.Detail.Uid, NumberStyles.None, CultureInfo.InvariantCulture) % USER_BUCKETS))
            {
                await WriteEntryAsync(archive, "users/" + users.Key.ToString("x2", CultureInfo.InvariantCulture) + ".json", users.ToArray(), cancellationToken);
            }
        }
        await limited.FlushAsync(cancellationToken);
    }

    private static async Task WriteEntryAsync<T>(ZipArchive archive, string path, T value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var entry = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
        await JsonSerializer.SerializeAsync(entry, value, WorkerProtocol.JsonOptions, cancellationToken);
    }
}
