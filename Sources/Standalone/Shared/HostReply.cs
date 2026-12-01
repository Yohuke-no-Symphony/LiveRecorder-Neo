namespace Yohuke.LiveRecorder.Standalone;

internal sealed record HostReply(long Id, System.Text.Json.JsonElement? Value = null, string? Error = null, string? Progress = null);
