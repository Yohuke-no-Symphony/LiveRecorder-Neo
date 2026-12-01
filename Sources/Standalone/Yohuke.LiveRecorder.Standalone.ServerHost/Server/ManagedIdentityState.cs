namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed record ManagedIdentityState(string Email, string? AdminId, string Password, string? PendingPassword,
    Dictionary<string, ManagedWorkerIdentity> Workers);
