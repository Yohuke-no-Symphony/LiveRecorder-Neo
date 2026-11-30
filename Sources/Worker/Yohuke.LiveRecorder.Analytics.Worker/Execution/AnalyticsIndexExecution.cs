using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AnalyticsIndexExecution(AnalyticsExecutionTransport transport, AnalyticsWorkspace workspace)
{
    private const string INDEX_FILE = "index.json";

    internal async Task RunAsync(AnalyticsJobExecution job, AnalyticsWorkerConfiguration settings)
    {
        var cancellationToken = job.Token;
        job.StartStage("Preparing");
        var input = await transport.GetInputAsync(job.Lease, cancellationToken);
        if (input.Fingerprint != job.Assignment.Fingerprint || input.Sources.Any(source => source.Length < 0))
        {
            throw new InvalidDataException("The analysis input does not match the assigned archive version.");
        }

        var sources = input.Sources.Where(source => source.IsAvailable).ToArray();
        var inputBytes = sources.Sum(source => source.Length);
        using var directory = workspace.Open(settings, inputBytes);
        var inputDirectory = Path.Combine(directory.DirectoryPath, "input");
        Directory.CreateDirectory(inputDirectory);
        job.FinishStage();

        var received = 0L;
        if (sources.Length > 0)
        {
            job.StartStage("Downloading");
        }
        foreach (var source in sources)
        {
            await transport.DownloadAsync(job.Lease, source, SourcePath(inputDirectory, source), settings.DownloadBytesPerSecond, count =>
            {
                received += count;
                directory.Written(count);
                job.ReportStage(100d * received / inputBytes);
            }, cancellationToken);
        }
        if (sources.Length > 0)
        {
            job.FinishStage();
        }

        job.StartStage("Indexing");
        using var reader = new EventArchiveReader();
        var index = await new OperationsAnalyticsIndexBuilder().BuildAsync(input,
            (source, token) => reader.EnumerateAsync(SourcePath(inputDirectory, source), token), cancellationToken);
        Directory.Delete(inputDirectory, recursive: true);
        directory.ReleaseInputs(inputBytes);

        var indexPath = Path.Combine(directory.DirectoryPath, INDEX_FILE);
        await using (var output = new FileStream(indexPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
        {
            using var limited = new AnalyticsOutputStream(output, directory);
            await JsonSerializer.SerializeAsync(limited, index, WorkerProtocol.JsonOptions, cancellationToken);
            await limited.FlushAsync(cancellationToken);
        }
        job.FinishStage();
        await transport.PublishAsync(job, directory.DirectoryPath, INDEX_FILE, settings.UploadBytesPerSecond);
    }

    private static string SourcePath(string directory, OperationsAnalyticsSource source) =>
        Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source.Id))) + ".jsonl");
}
