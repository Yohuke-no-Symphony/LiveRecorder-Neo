namespace Yohuke.LiveRecorder.Standalone;

internal sealed record UpdatePreferences(bool Automatic = true, DateTimeOffset? LastCheck = null,
    string? LastRelease = null, string? LastTag = null);
