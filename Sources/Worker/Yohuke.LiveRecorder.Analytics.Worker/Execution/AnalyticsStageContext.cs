using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Worker.Common.Stages;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class AnalyticsStageContext(Action<WorkerStageDefinition, WorkerStageSnapshot, IReadOnlyList<WorkerStageSnapshot>> publish)
    : WorkerStageContext([], static () => { }, publish)
{
}
