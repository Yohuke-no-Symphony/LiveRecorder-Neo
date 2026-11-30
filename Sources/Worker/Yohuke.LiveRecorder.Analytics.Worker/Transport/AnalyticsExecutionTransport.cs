using System.Security.Cryptography;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;
using Yohuke.LiveRecorder.Worker.Common.Storage;

namespace Yohuke.LiveRecorder.Analytics.Worker.Transport;

internal sealed class AnalyticsExecutionTransport(WorkerConnectionOptions options, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly WorkerTransferClient client = new(options, "api/worker/analytics/jobs", "X-Analytics-Attempt", "X-Analytics-Lease-Token", handler);

    internal Task<OperationsAnalyticsInput> GetInputAsync(WorkerTransferLease lease, CancellationToken cancellationToken) =>
        client.GetJsonAsync<OperationsAnalyticsInput>(lease, "input", cancellationToken);

    internal Task<OperationsAnalyticsReportInput> GetReportInputAsync(WorkerTransferLease lease, CancellationToken cancellationToken) =>
        client.GetJsonAsync<OperationsAnalyticsReportInput>(lease, "report-input", cancellationToken);

    internal Task DownloadAsync(WorkerTransferLease lease, OperationsAnalyticsSource source, string path, long bytesPerSecond,
        Action<int> written, CancellationToken cancellationToken) =>
        DownloadAsync(lease, "sources/" + Uri.EscapeDataString(source.Id), source.Length, null, path, bytesPerSecond, written, cancellationToken);

    internal Task DownloadReportSourceAsync(WorkerTransferLease lease, OperationsAnalyticsReportSource source, string path, long bytesPerSecond,
        Action<int> written, CancellationToken cancellationToken) =>
        DownloadAsync(lease, "report-sources/" + Uri.EscapeDataString(source.Id), source.Length, source.Sha256, path, bytesPerSecond, written, cancellationToken);

    private async Task DownloadAsync(WorkerTransferLease lease, string endpoint, long expectedLength, string? sha256, string path, long bytesPerSecond,
        Action<int> written, CancellationToken cancellationToken)
    {
        using var request = client.CreateRequest(HttpMethod.Get, lease, endpoint);
        using var response = await client.SendHeadersAsync(request, cancellationToken);
        await client.RequireSuccessAsync(request, response, cancellationToken);
        if (response.Content.Headers.ContentLength is { } length && length != expectedLength)
        {
            throw new InvalidDataException("The coordinator returned a different archive length.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
        using var hash = sha256 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        var remaining = expectedLength;
        while (await client.ReadWithTimeoutAsync(input, buffer, cancellationToken) is var count && count > 0)
        {
            if (count > remaining)
            {
                throw new InvalidDataException("The analysis archive exceeds its fixed length.");
            }
            await client.WaitForDownloadAsync(count, bytesPerSecond, cancellationToken);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            hash?.AppendData(buffer, 0, count);
            written(count);
            remaining -= count;
        }
        if (remaining != 0)
        {
            throw new InvalidDataException("The analysis archive is incomplete.");
        }
        if (hash is not null && Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256)
        {
            throw new InvalidDataException("The report did not receive the assigned archive index.");
        }
        await output.FlushAsync(cancellationToken);
    }

    internal async Task PublishAsync(AnalyticsJobExecution job, string directory, string fileName, long bytesPerSecond)
    {
        var cancellationToken = job.Token;
        job.StartStage("Uploading");
        var artifact = (await WorkerArtifactStore.CaptureAsync(directory, [fileName], cancellationToken)).Single();
        await client.UploadFileAsync(job.Lease, Path.Combine(directory, fileName), "index", artifact.Length,
            bytesPerSecond, cancellationToken, sent => job.ReportStage(100d * sent / artifact.Length));
        job.FinishStage();

        job.StartStage("Reporting");
        var upload = new OperationsAnalyticsIndexUpload
        {
            Fingerprint = job.Assignment.Fingerprint,
            Length = artifact.Length,
            Sha256 = artifact.Sha256,
            Stages = job.Snapshot().Stages.Select(stage => new OperationsAnalyticsStage(stage.Id, stage.State, stage.Progress,
                stage.StartedAtUtc, stage.FinishedAtUtc, stage.ElapsedMs, stage.ErrorCode)).ToArray()
        };
        await client.PostJsonAsync(job.Lease, "complete", upload, cancellationToken, timeout: TimeSpan.FromMinutes(2), retries: 3);
        job.FinishStage();
    }

    internal Task FinishAsync(WorkerTransferLease lease, WorkerJobResult result, CancellationToken cancellationToken) =>
        client.PostJsonAsync(lease, "finish", result, cancellationToken, retries: 2);

    public void Dispose() => client.Dispose();
}
