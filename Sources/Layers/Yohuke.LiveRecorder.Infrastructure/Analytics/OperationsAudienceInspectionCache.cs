using System.Security.Cryptography;
using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAudienceInspectionCache
{
    internal static string Key<T>(T identity) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity, JsonFiles.Options)));

    internal static async Task<T> ReadOrBuildAsync<T>(IAppPaths paths, IMongoContext context, string parentJobId, string name,
        Func<T, bool> matches, Func<CancellationToken, Task<T>> build, CancellationToken cancellationToken)
        where T : class
    {
        var directory = Path.Combine("ai", "contexts", parentJobId, "session-inspection");
        var file = MediaPaths.Resolve(paths.DataDirectory, Path.Combine(directory, name + ".json"));
        await using var guard = await MediaJobExecutionLock.AcquireAsync(paths, "ai-inspection-" + Key(directory), cancellationToken);
        var cached = await ReadAsync<T>(file, cancellationToken);
        if (cached is not null && matches(cached))
        {
            return cached;
        }
        var result = await build(cancellationToken);
        await using var parent = await AiJobExecutionService.LockJobAsync(paths, parentJobId, cancellationToken);
        var jobs = context.Collection<AiAnalysisJob>("ai_analysis_jobs").WithReadPreference(ReadPreference.Primary);
        if (await jobs.Find(job => job.Id == parentJobId && job.AudienceCoordinator && !job.CancelRequested &&
            job.ErrorCode == null && job.AudienceStopState == null && (job.State == "Queued" || job.State == "Running"))
            .AnyAsync(cancellationToken))
        {
            await JsonFiles.WriteAsync(file, result, cancellationToken);
        }
        return result;
    }

    private static async Task<T?> ReadAsync<T>(string file, CancellationToken cancellationToken) where T : class
    {
        try
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonFiles.Options, cancellationToken);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }
}
