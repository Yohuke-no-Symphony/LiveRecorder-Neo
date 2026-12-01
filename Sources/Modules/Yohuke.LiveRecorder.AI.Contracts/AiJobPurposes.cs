namespace Yohuke.LiveRecorder.Domain;

/// <summary>共享 AI 队列中彼此独立的任务用途。</summary>
public static class AiJobPurposes
{
    public const string ANALYSIS = "Analysis";
    public const string LIVE_MARKERS = "LiveMarkers";
    public const string AUDIENCE_PREFERENCES = "AudiencePreferences";
    public const string OPERATIONS_QUESTION = "OperationsQuestionAnswer";
}
