using System.Security.Cryptography;
using System.Text;

namespace Yohuke.LiveRecorder.Worker.Common.Storage;

internal static class AgentWorkerStoragePaths
{
    private const string LIVE_MARKER_DIRECTORY = "live-recorder-ai-worker";

    internal static string CheckpointCatalog(string settingsPath) => Path.GetFullPath(settingsPath) + ".ai-checkpoints.json";

    internal static string LiveMarkerRoot(string workspace, string workerId) =>
        Path.Combine(Path.GetFullPath(workspace), LIVE_MARKER_DIRECTORY, WorkerKey(workerId));

    internal static IEnumerable<string> ReadLiveMarkerRoots(string catalogPath, string workerId)
    {
        if (!File.Exists(catalogPath))
        {
            return [];
        }
        var workerKey = WorkerKey(workerId);
        return WorkerJsonFileStore.Read<List<string>>(catalogPath).Where(root =>
            Path.IsPathFullyQualified(root) && Path.GetFileName(root) == workerKey
            && Path.GetFileName(Path.GetDirectoryName(root)) == LIVE_MARKER_DIRECTORY);
    }

    private static string WorkerKey(string workerId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(workerId)));
}
