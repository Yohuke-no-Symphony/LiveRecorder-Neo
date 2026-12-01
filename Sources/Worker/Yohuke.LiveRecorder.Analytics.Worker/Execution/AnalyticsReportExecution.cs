using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Analytics.Worker.Transport;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AnalyticsReportExecution(AnalyticsExecutionTransport transport, AnalyticsWorkspace workspace)
{
    private const string REPORT_FILE = "report.zip";
    private const double AGGREGATION_PROGRESS_PERCENT = 90;

    internal async Task RunAsync(AnalyticsJobExecution job, AnalyticsWorkerConfiguration settings)
    {
        var cancellationToken = job.Token;
        job.StartStage("Preparing");
        var input = await transport.GetReportInputAsync(job.Lease, cancellationToken);
        if (input.ReportId != job.Assignment.JobId || input.Fingerprint != job.Assignment.Fingerprint
            || input.Sources.Any(source => source.Length <= 0 || source.Sha256 is not { Length: 64 } || !source.Sha256.All(char.IsAsciiHexDigitLower)))
        {
            throw new InvalidDataException("The report input does not match the assigned snapshot.");
        }

        using var directory = workspace.Open(settings, 0);
        var path = Path.Combine(directory.DirectoryPath, "source.json");
        var filesDownloaded = 0;
        job.FinishStage();
        job.StartStage(input.Sources.Length == 0 ? "Aggregating" : "Downloading");
        var result = await new OperationsAnalyticsReportBuilder().BuildAsync(input, ReadIndexAsync, cancellationToken);
        job.ReportStage(AGGREGATION_PROGRESS_PERCENT);
        await AnalyticsReportArtifact.WriteAsync(result, Path.Combine(directory.DirectoryPath, REPORT_FILE), directory, cancellationToken);
        job.FinishStage();
        await transport.PublishAsync(job, directory.DirectoryPath, REPORT_FILE, settings.UploadBytesPerSecond);

        async Task<OperationsAnalyticsIndex> ReadIndexAsync(OperationsAnalyticsReportSource source, CancellationToken token)
        {
            directory.Reserve(source.Length);
            var received = 0L;
            job.ReportStage(100d * filesDownloaded / input.Sources.Length, substate: "Downloading");
            await transport.DownloadReportSourceAsync(job.Lease, source, path, settings.DownloadBytesPerSecond, count =>
            {
                received += count;
                directory.Written(count);
                var fraction = filesDownloaded + received / (double)source.Length;
                job.ReportStage(100d * fraction / input.Sources.Length, substate: "Downloading");
            }, token);
            filesDownloaded++;
            job.ReportStage(100d * filesDownloaded / input.Sources.Length);
            if (filesDownloaded == input.Sources.Length)
            {
                job.FinishStage();
                job.StartStage("Aggregating");
            }
            OperationsAnalyticsIndex index;
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                index = await JsonSerializer.DeserializeAsync<OperationsAnalyticsIndex>(stream, WorkerProtocol.JsonOptions, token)
                    ?? throw new InvalidDataException("The report index was empty.");
            }
            File.Delete(path);
            directory.ReleaseInputs(source.Length);
            return index;
        }
    }
}
