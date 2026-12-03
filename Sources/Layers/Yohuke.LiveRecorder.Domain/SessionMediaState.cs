namespace Yohuke.LiveRecorder.Domain;

/// <summary>场次的录像可用性。</summary>
public enum SessionMediaState
{
    Available = 0,
    None,
    InTrash,
    Purged
}
