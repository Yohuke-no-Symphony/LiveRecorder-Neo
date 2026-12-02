using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Application.AI;

/// <summary>运营报表发起账号可见的一轮问题、过程及结果。</summary>
public sealed record OperationsAiQuestionTurn
{
    public string Id { get; init; } = "";
    public long Revision { get; init; }
    public string Question { get; init; } = "";
    public IReadOnlyList<OperationsQuestionReply> Replies { get; init; } = [];
    public string State { get; init; } = "Queued";
    public string Draft { get; init; } = "";
    public OperationsQuestionAnswer? Answer { get; init; }
    public OperationsQuestionClarification? Clarification { get; init; }
    public IReadOnlyList<AiAudienceEvidence> Evidence { get; init; } = [];
    public IReadOnlyList<OperationsQuestionActivity> Activities { get; init; } = [];
    public IReadOnlyList<OperationsAiRoomAlias> RoomAliases { get; init; } = [];
    public IReadOnlyList<OperationsQuestionUserAlias> UserAliases { get; init; } = [];
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? FinishedAtUtc { get; init; }
    public string? ErrorCode { get; init; }
    public bool CancelRequested { get; init; }
}
