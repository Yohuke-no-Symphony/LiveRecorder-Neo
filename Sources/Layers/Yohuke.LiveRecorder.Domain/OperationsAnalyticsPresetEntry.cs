using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>按账号持久化的运营报表预设。</summary>
public sealed class OperationsAnalyticsPresetEntry : Entity
{
    public const string COLLECTION = "operationsAnalyticsPresets";

    public string OwnerId { get; init; } = "";
    public string Name { get; init; } = "";
    public string[] RoomIds { get; init; } = [];
    public OperationsAnalyticsParameters Parameters { get; init; } = new();
}
