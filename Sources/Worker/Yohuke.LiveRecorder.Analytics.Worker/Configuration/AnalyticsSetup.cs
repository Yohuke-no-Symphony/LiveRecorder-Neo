using Spectre.Console;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Analytics.Worker.Configuration;

internal static class AnalyticsSetup
{
    internal static WorkerConfiguration Configure(WorkerConfiguration value)
    {
        if (Console.IsInputRedirected || !AnsiConsole.Profile.Capabilities.Interactive)
        {
            throw new InvalidOperationException("Run 'register' or 'config' in an interactive terminal, or prepare settings.json.");
        }

        AnsiConsole.MarkupLine("[bold]Analytics worker configuration[/]");
        var current = WorkerConfigurationProjection.ToAnalytics(value);
        var temporaryDirectory = string.IsNullOrWhiteSpace(current.TempDirectory)
            ? Path.Combine(Path.GetTempPath(), "Yohuke.LiveRecorder") : current.TempDirectory;
        var result = WorkerConfigurationProjection.ToLegacy(current with
        {
            TempDirectory = Path.GetFullPath(AnsiConsole.Prompt(new TextPrompt<string>("Temporary directory")
                .DefaultValue(temporaryDirectory).Validate(input => !string.IsNullOrWhiteSpace(input))).Trim()),
            MaxConcurrentJobs = AnsiConsole.Prompt(new TextPrompt<int>("Concurrent analytics jobs")
                .DefaultValue(current.MaxConcurrentJobs).Validate(input => input is >= 1 and <= 64)),
            MaxCacheBytes = Bytes("Temporary workspace limit (GiB)", current.MaxCacheBytes, 1024d * 1024 * 1024, 1d / 1024),
            MinimumFreeBytes = Bytes("Minimum free disk space (GiB)", current.MinimumFreeBytes, 1024d * 1024 * 1024, 0),
            DownloadBytesPerSecond = Bytes("Download limit (MiB/s, 0 for unlimited)", current.DownloadBytesPerSecond, 1024d * 1024, 0),
            UploadBytesPerSecond = Bytes("Upload limit (MiB/s, 0 for unlimited)", current.UploadBytesPerSecond, 1024d * 1024, 0)
        });
        WorkerConfigurationValidation.Validate(result, "Analytics");
        return result;
    }

    private static long Bytes(string label, long current, double unit, double minimum)
    {
        var value = AnsiConsole.Prompt(new TextPrompt<double>(label).DefaultValue(current / unit)
            .Validate(input => double.IsFinite(input) && input >= minimum && input < long.MaxValue / unit));
        return checked((long)(value * unit));
    }
}
