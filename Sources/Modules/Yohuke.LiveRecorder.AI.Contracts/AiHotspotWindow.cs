namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>以录播起点为坐标的讨论候选区间及其代表分钟。</summary>
public sealed record AiHotspotWindow(string SourceId, double FromMs, double ToMs, double PeakMs, int DanmuUsers, int DanmuCount);
