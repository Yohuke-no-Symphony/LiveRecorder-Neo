using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAnalyticsIndexStore(IAppPaths paths)
{
    internal Task<FileStream> LockAsync(string sessionId, CancellationToken cancellationToken) =>
        MediaJobExecutionLock.AcquireAsync(paths, "operations-analytics-" + Key(sessionId), cancellationToken);

    internal string IndexPath(OperationsAnalyticsJob job) => ArtifactPath(job, "index");

    internal string UploadPath(OperationsAnalyticsJob job) => ArtifactPath(job, "upload");

    internal string ReportInputPath(OperationsAnalyticsJob job) =>
        MediaPaths.Resolve(paths.DataDirectory, Path.Combine(RelativeDirectory(job), "input.json"));

    internal bool HasIndex(OperationsAnalyticsJob job)
    {
        var file = new FileInfo(IndexPath(job));
        return job.IndexSha256 is not null && file.Exists && file.Length == job.IndexLength;
    }

    internal void DeleteReport(OperationsAnalyticsJob job)
    {
        if (job.Kind != OperationsAnalyticsAssignment.BUILD_REPORT)
        {
            throw new ArgumentException("The job is not a report.", nameof(job));
        }
        var directory = Path.GetDirectoryName(ReportInputPath(job))!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    internal void Prune(OperationsAnalyticsJob job)
    {
        var directory = MediaPaths.Resolve(paths.DataDirectory, RelativeDirectory(job));
        if (!Directory.Exists(directory))
        {
            return;
        }

        var retainedIndex = job.State is "Completed" or "Running" ? Path.GetFileName(IndexPath(job)) : null;
        var retainedUpload = job.State == "Running" ? Path.GetFileName(UploadPath(job)) : null;
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(file);
            if (name == retainedIndex || name == retainedUpload ||
                Path.GetExtension(name) is not (".index" or ".upload") ||
                !int.TryParse(Path.GetFileNameWithoutExtension(name), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }
            File.Delete(file);
        }
    }

    private string ArtifactPath(OperationsAnalyticsJob job, string extension) =>
        MediaPaths.Resolve(paths.DataDirectory, Path.Combine(RelativeDirectory(job),
            job.Attempt.ToString(CultureInfo.InvariantCulture) + "." + extension));

    private static string RelativeDirectory(OperationsAnalyticsJob job) => Path.Combine("operations-analytics",
        job.Kind == OperationsAnalyticsAssignment.BUILD_REPORT ? "reports" : "indexes", Key(job.Id));

    private static string Key(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
