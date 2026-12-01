namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>当前问答回合已处理的答复、证据和恢复阶段。</summary>
public sealed class OperationsQuestionMemory
{
    public int AppliedReplies { get; set; }
    public List<AiAudienceEvidence> Evidence { get; set; } = [];
}
