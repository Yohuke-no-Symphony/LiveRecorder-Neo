using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Standalone;

[JsonConverter(typeof(JsonStringEnumConverter<DesktopCloseBehavior>))]
internal enum DesktopCloseBehavior
{
    Ask,
    MinimizeToTray,
    Exit
}
