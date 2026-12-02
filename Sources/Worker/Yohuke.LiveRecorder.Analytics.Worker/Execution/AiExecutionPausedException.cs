namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AiExecutionPausedException(string message = "AI execution requires coordinator confirmation.") : IOException(message);
