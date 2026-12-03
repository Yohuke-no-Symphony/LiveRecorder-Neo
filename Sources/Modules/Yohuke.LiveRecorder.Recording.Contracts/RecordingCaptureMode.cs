using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Recording.Contracts;

/// <summary>Specifies which streams a logical broadcast captures.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RecordingCaptureMode>))]
public enum RecordingCaptureMode
{
    Video = 0,
    DataOnly = 1
}
