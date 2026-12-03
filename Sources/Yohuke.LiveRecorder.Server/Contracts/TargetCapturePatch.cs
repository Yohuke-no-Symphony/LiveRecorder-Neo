namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>更新主播的独立采集选择或录制参数，保留未指定的字段。</summary>
public sealed class TargetCapturePatch
{
    public bool? VideoEnabled { get; init; }
    public bool? LiveDataEnabled { get; init; }
    internal bool HasAccount { get; private set; }
    internal bool HasQuality { get; private set; }
    internal bool HasSegmentBytes { get; private set; }

    public string? AccountId
    {
        get;
        init
        {
            field = value;
            HasAccount = true;
        }
    }

    public int? Quality
    {
        get;
        init
        {
            field = value;
            HasQuality = true;
        }
    }

    public long? SegmentBytes
    {
        get;
        init
        {
            field = value;
            HasSegmentBytes = true;
        }
    }
}
