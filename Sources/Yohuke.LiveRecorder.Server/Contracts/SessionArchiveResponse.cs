using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>历史直播档案的场次资料和媒体可用性。</summary>
public sealed class SessionArchiveResponse(BroadcastSession session, double durationMs, double? analysisDurationMs = null)
{
    public string Id => session.Id;
    public string StreamerId => session.StreamerId;
    public long RoomId => session.RoomId;
    public string Title => session.Title;
    public DateTime StartedAtUtc => session.StartedAtUtc;
    public DateTime? EndedAtUtc => session.EndedAtUtc;
    public string MediaState => session.MediaState.ToString();
    public string ArchiveState => (session.ArchiveState == SessionArchiveState.Legacy ? SessionArchiveState.Available : session.ArchiveState).ToString();
    public double DurationMs => durationMs;
    public double? AnalysisDurationMs => analysisDurationMs ?? session.ArchiveAnalysisDurationMs;
    public bool HasDanmu => session.HasDanmu;
}
