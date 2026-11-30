using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAudiencePreferencesStages
{
    internal const string PREPARING = "Preparing";
    internal const string ANALYZING = "Analyzing";
    internal const string SUMMARIZING = "Summarizing";
    internal const string REPORTING = "Reporting";

    internal static List<WorkerStageSnapshot> Prepared(DateTime startedAt, DateTime finishedAt, TimeSpan elapsed) =>
    [
        new()
        {
            Id = PREPARING, State = "Completed", Progress = 100, StartedAtUtc = startedAt,
            FinishedAtUtc = finishedAt, ElapsedMs = elapsed.TotalMilliseconds
        },
        new() { Id = ANALYZING, State = "Waiting" },
        new() { Id = SUMMARIZING },
        new() { Id = REPORTING }
    ];

    internal static void UpdateAnalysis(AiAnalysisJob root, IReadOnlyList<AiAnalysisJob> parts, int count, DateTime now)
    {
        var analysis = Get(root, ANALYZING);
        if (analysis.State is not ("Waiting" or "Running"))
        {
            return;
        }

        var startedAt = parts.SelectMany(part => part.Stages).Where(stage => stage.Id == ANALYZING)
            .Select(stage => stage.StartedAtUtc).Min();
        if (startedAt is { } started && (analysis.StartedAtUtc is null || analysis.StartedAtUtc > started))
        {
            analysis.StartedAtUtc = started;
        }
        if (analysis.StartedAtUtc is not null || parts.Any(part => part.State == "Running" || part.ModelRequests > 0))
        {
            analysis.State = "Running";
        }
        if (count > 0)
        {
            var progress = Math.Clamp(parts.Sum(part => part.Progress) / count, 0, 100);
            analysis.Progress = Math.Max(analysis.Progress, progress);
        }
        if (analysis.StartedAtUtc is { } begin)
        {
            analysis.ElapsedMs = Math.Max(0, (now - begin).TotalMilliseconds);
        }
    }

    internal static void FinishAnalysis(AiAnalysisJob root, IReadOnlyList<AiAnalysisJob> parts, DateTime now)
    {
        var analysis = Get(root, ANALYZING);
        if (analysis.State == "Completed")
        {
            return;
        }
        var lastReportedAt = parts.Select(part => part.Stages.FirstOrDefault(stage => stage.Id == ANALYZING)?.FinishedAtUtc
            ?? part.FinishedAtUtc).Max();
        Finish(analysis, "Completed", lastReportedAt ?? now, null);
    }

    internal static void Begin(AiAnalysisJob root, string id, DateTime now)
    {
        var stage = Get(root, id);
        if (stage.State is "Pending" or "Waiting")
        {
            stage.State = "Running";
            stage.StartedAtUtc = now;
        }
    }

    internal static void Complete(AiAnalysisJob root, string id, DateTime now)
    {
        var stage = Get(root, id);
        if (stage.State == "Running")
        {
            Finish(stage, "Completed", now, null);
        }
    }

    internal static void Stop(AiAnalysisJob root, string state, string errorCode, DateTime now)
    {
        var analysis = Get(root, ANALYZING);
        var current = root.Stages.LastOrDefault(stage => stage.State == "Running")
            ?? (analysis.State == "Waiting" ? analysis : null);
        if (current is not null)
        {
            Finish(current, state, now, errorCode);
        }
        foreach (var pending in root.Stages.Where(stage => stage.State == "Pending"))
        {
            pending.State = "Skipped";
        }
    }

    private static void Finish(WorkerStageSnapshot stage, string state, DateTime now, string? errorCode)
    {
        stage.State = state;
        stage.FinishedAtUtc = now;
        stage.ErrorCode = errorCode;
        if (stage.StartedAtUtc is { } started)
        {
            stage.ElapsedMs = Math.Max(0, (now - started).TotalMilliseconds);
        }
        if (state == "Completed")
        {
            stage.Progress = 100;
        }
    }

    private static WorkerStageSnapshot Get(AiAnalysisJob root, string id)
    {
        if (root.Stages.Count == 0)
        {
            root.Stages = [
                new() { Id = PREPARING, State = root.AudienceInput is null ? "Pending" : "Completed", Progress = root.AudienceInput is null ? 0 : 100 },
                new() { Id = ANALYZING, State = "Waiting" },
                new() { Id = SUMMARIZING },
                new() { Id = REPORTING }
            ];
        }
        return root.Stages.Single(stage => stage.Id == id);
    }
}
