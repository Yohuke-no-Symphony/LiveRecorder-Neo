namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class AnalyticsAudienceIdentity
{
    internal static bool IsInteraction(string kind) => kind is "Danmu" or "Gift" or "SuperChat" or "Guard" or "RedPocket";

    internal static string? NameOrNull(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
