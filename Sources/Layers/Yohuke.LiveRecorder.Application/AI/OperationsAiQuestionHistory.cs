namespace Yohuke.LiveRecorder.Application.AI;

/// <summary>报表问答的可用状态与账号私有的历史。</summary>
public sealed record OperationsAiQuestionHistory(bool Enabled, bool WorkerAvailable, IReadOnlyList<OperationsAiQuestionTurn> Turns,
    IReadOnlyList<OperationsAiRoomAlias> RoomAliases, string? NextBefore);
