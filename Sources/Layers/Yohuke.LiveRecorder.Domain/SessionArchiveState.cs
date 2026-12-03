namespace Yohuke.LiveRecorder.Domain;

/// <summary>场次数据的存档状态。</summary>
public enum SessionArchiveState
{
    Legacy = 0,
    Available,
    NotCaptured,
    Purged,
    Missing,
    InTrash
}
