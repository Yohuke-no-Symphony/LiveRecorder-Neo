using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Application.AI;

/// <summary>发起人可读取的偏好作业状态、结果及其引用证据。</summary>
public sealed record AiAudiencePreferencesStatus(
    bool Enabled,
    bool WorkerAvailable,
    AiAnalysisJobSummary? Job = null,
    AiAudiencePreferencesResult? Result = null,
    IReadOnlyList<AiAudienceEvidence>? Evidence = null)
{
    public IReadOnlyList<OperationsAiRoomAlias> RoomAliases { get; init; } = [];
}
