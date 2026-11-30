using System.Globalization;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAudienceAnalysisDiagnostics
{
    internal static Task RecordPartStopAsync(TaskEventLogStore? events, AiAnalysisJob part, CancellationToken cancellationToken) =>
        part.State is "Failed" or "Partial" or "Interrupted"
            ? RecordAsync(events, part, "part-stop", $"Ended with status {part.State}", part.ErrorCode ?? "AI_PROCESS_INTERRUPTED", cancellationToken)
            : Task.CompletedTask;

    internal static Task RecordRecoveryRejectionAsync(TaskEventLogStore? events, AiAnalysisJob part, string code, CancellationToken cancellationToken) =>
        RecordAsync(events, part, "recovery-rejected", "Recovery rejected", code, cancellationToken);

    private static Task RecordAsync(TaskEventLogStore? events, AiAnalysisJob part, string kind, string summary, string code,
        CancellationToken cancellationToken)
    {
        if (events is null || part.Purpose != AiJobPurposes.AUDIENCE_PREFERENCES || part.AudienceParentId is not { Length: > 0 } rootId)
        {
            return Task.CompletedTask;
        }
        var errorCode = SafeCode(code);
        var eventId = FormattableString.Invariant($"{kind}:{part.Id}:{part.Attempt}:{part.ExecutionRevision}:{part.CheckpointSequence}:{errorCode}");
        var message = FormattableString.Invariant(
            $"AI audience part {(long)part.AudiencePartIndex + 1} ({part.Id}), attempt {part.Attempt}, checkpoint {part.CheckpointSequence}. {summary} ({errorCode}).");
        return events.WriteAudienceAnalysisAsync(rootId, eventId, message,
            part.FinishedAtUtc ?? part.LastProgressAtUtc ?? part.CreatedAtUtc, cancellationToken);
    }

    private static string SafeCode(string code)
    {
        if (code.StartsWith("AI_", StringComparison.Ordinal) && Enum.TryParse<MessageCode>(code, out var value)
            && Enum.IsDefined(value) && value.ToString() == code)
        {
            return code;
        }
        if (code.StartsWith("AI_HTTP_", StringComparison.Ordinal) && int.TryParse(code.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture,
                out var status) && status is >= 100 and <= 599)
        {
            return FormattableString.Invariant($"AI_HTTP_{status}");
        }
        return "AI_PROCESS_INTERRUPTED";
    }
}
