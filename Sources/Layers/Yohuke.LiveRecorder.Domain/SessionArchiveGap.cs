namespace Yohuke.LiveRecorder.Domain;

/// <summary>供历史分析使用的原始时间轴空档。</summary>
public sealed class SessionArchiveGap
{
    public double StartMs { get; set; }
    public double EndMs { get; set; }
}
