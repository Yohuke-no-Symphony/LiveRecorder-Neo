namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record PlatformRequestDeferral(string Kind, string JobId, string WorkerId, string CredentialHash, string TokenHash,
    DateTime UntilUtc, bool Parallel, string? Uid = null);
