using Spectre.Console;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Agent.Worker.Configuration;

internal static class AgentSetup
{
    internal static WorkerConfiguration Configure(WorkerConfiguration value)
    {
        if (Console.IsInputRedirected || !AnsiConsole.Profile.Capabilities.Interactive)
        {
            throw new InvalidOperationException("Run 'register' or 'config' in an interactive terminal, or prepare settings.json.");
        }

        AnsiConsole.MarkupLine("[bold]Agent worker configuration[/]");
        var current = WorkerConfigurationProjection.ToAgent(value);
        var result = WorkerConfigurationProjection.ToLegacy(current with
        {
            PythonExecutable = AnsiConsole.Prompt(new TextPrompt<string>("Python executable (absolute path, empty for bundled interpreter)")
                .AllowEmpty().DefaultValue(current.PythonExecutable)).Trim(),
            PythonWorkDirectory = Path.GetFullPath(AnsiConsole.Prompt(new TextPrompt<string>("Python workspace directory")
                .DefaultValue(string.IsNullOrEmpty(current.PythonWorkDirectory) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yohuke.LiveRecorder", "agent", "python-work") : current.PythonWorkDirectory)).Trim()),
            MaxConcurrentJobs = AnsiConsole.Prompt(new TextPrompt<int>("Concurrent agent jobs")
                .DefaultValue(current.MaxConcurrentJobs).Validate(input => input is >= 1 and <= 64)),
            MaxCacheBytes = Bytes("Live marker cache limit (GiB)", current.MaxCacheBytes, 1024d * 1024 * 1024, 1d / 1024),
            MinimumFreeBytes = Bytes("Minimum free disk space (GiB)", current.MinimumFreeBytes, 1024d * 1024 * 1024, 0),
        });
        WorkerConfigurationValidation.Validate(result, "Agent");
        return result;
    }

    private static long Bytes(string label, long current, double unit, double minimum)
    {
        var value = AnsiConsole.Prompt(new TextPrompt<double>(label).DefaultValue(current / unit)
            .Validate(input => double.IsFinite(input) && input >= minimum && input < long.MaxValue / unit));
        return checked((long)(value * unit));
    }
}
