using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

internal static class WorkerConfigurationValidation
{
    internal static void Validate(WorkerConfiguration configuration, string kind = "Transcoding")
    {
        WorkerConfigurationPolicy.Validate(configuration, kind);
        if (kind == "Agent")
        {
            if (!Path.IsPathFullyQualified(configuration.PythonWorkDirectory) ||
                configuration.PythonExecutable.Length > 0 && !Path.IsPathFullyQualified(configuration.PythonExecutable))
            {
                throw new InvalidDataException("Configure an absolute Python workspace and executable path using config.");
            }
            return;
        }
        if (string.IsNullOrWhiteSpace(configuration.TempDirectory) || !Path.IsPathFullyQualified(configuration.TempDirectory))
        {
            throw new InvalidDataException(kind switch
            {
                "Recording" => "Configure an absolute persistent recording spool directory using 'config'.",
                "Analytics" => "Configure an absolute analytics workspace directory using 'config'.",
                _ => "Configure FFmpeg, ffprobe and an absolute temporary directory using 'config'."
            });
        }
    }
}
