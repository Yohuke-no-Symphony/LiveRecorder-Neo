using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Analytics.Worker.Storage;

internal sealed class AnalyticsWorkspace(string binding, Action<string> log) : IDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, FileStream> roots = new(StringComparer.Ordinal);
    private readonly HashSet<AnalyticsJobWorkspace> jobs = [];

    internal long FreeBytes(string temporaryDirectory)
    {
        lock (gate)
        {
            return FindDrive(OpenRoot(temporaryDirectory)).AvailableFreeSpace;
        }
    }

    internal AnalyticsJobWorkspace Open(AnalyticsWorkerConfiguration configuration, long inputBytes)
    {
        lock (gate)
        {
            foreach (var finished in jobs.Where(job => job.Finished).ToArray())
            {
                if (TryDelete(finished.DirectoryPath))
                {
                    jobs.Remove(finished);
                }
            }
            var root = OpenRoot(configuration.TempDirectory);
            var directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
            var job = new AnalyticsJobWorkspace(this, directory, FindDrive(root), configuration);
            Reserve(job, inputBytes);
            Directory.CreateDirectory(directory);
            jobs.Add(job);
            return job;
        }
    }

    internal void Reserve(AnalyticsJobWorkspace job, long bytes)
    {
        lock (gate)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes);
            var reserved = jobs.Sum(item => item.ReservedBytes);
            var pending = jobs.Where(item => item.Drive.Name == job.Drive.Name).Sum(item => item.PendingBytes);
            if (bytes > job.Configuration.MaxCacheBytes - reserved
                || bytes > job.Drive.AvailableFreeSpace - job.Configuration.MinimumFreeBytes - pending)
            {
                throw new AnalyticsWorkspaceCapacityException();
            }
            job.ReservedBytes += bytes;
            job.PendingBytes += bytes;
        }
    }

    internal void Written(AnalyticsJobWorkspace job, int bytes)
    {
        lock (gate)
        {
            job.PendingBytes -= bytes;
        }
    }

    internal void ReleaseInputs(AnalyticsJobWorkspace job, long inputBytes)
    {
        lock (gate)
        {
            job.ReservedBytes -= inputBytes;
        }
    }

    internal void Close(AnalyticsJobWorkspace job)
    {
        lock (gate)
        {
            job.Finished = true;
            job.PendingBytes = 0;
            if (TryDelete(job.DirectoryPath))
            {
                jobs.Remove(job);
            }
        }
    }

    private string OpenRoot(string temporaryDirectory)
    {
        var root = Path.Combine(Path.GetFullPath(temporaryDirectory), "live-recorder-analytics-worker", binding);
        var jobsRoot = Path.Combine(root, "jobs");
        if (roots.ContainsKey(root))
        {
            return jobsRoot;
        }
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(root);
        }
        else
        {
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var rootLock = new FileStream(Path.Combine(root, ".worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            Directory.CreateDirectory(jobsRoot);
            foreach (var directory in Directory.EnumerateDirectories(jobsRoot))
            {
                if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _)
                    && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            roots.Add(root, rootLock);
            return jobsRoot;
        }
        catch
        {
            rootLock.Dispose();
            throw;
        }
    }

    private bool TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log("Could not clean the analysis workspace (" + error.GetType().Name + ").");
            return false;
        }
    }

    private static DriveInfo FindDrive(string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return DriveInfo.GetDrives().Where(drive => drive.IsReady
                && (path.Equals(drive.Name, comparison) || path.StartsWith(Path.EndsInDirectorySeparator(drive.Name)
                    ? drive.Name : drive.Name + Path.DirectorySeparatorChar, comparison)))
            .MaxBy(drive => drive.Name.Length)
            ?? throw new IOException("Unable to determine analytics workspace disk capacity.");
    }

    public void Dispose()
    {
        foreach (var root in roots.Values)
        {
            root.Dispose();
        }
    }
}
