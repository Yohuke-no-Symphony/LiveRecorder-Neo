namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed record PlatformRequestLease(string Kind, string JobId, string WorkerId, string CredentialHash, string TokenHash,
    string StreamerUid, DateTime IssuedAtUtc, DateTime UntilUtc, string? AccountId = null, string? Uid = null,
    string? AccountVersion = null);
