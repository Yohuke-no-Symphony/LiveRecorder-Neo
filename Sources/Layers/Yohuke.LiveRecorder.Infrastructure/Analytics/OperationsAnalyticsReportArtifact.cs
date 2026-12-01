using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsReportArtifact
{
    internal static async Task<T?> ReadAsync<T>(string path, string entryName, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        return await ReadEntryAsync<T>(archive, entryName, cancellationToken);
    }

    internal static async Task<OperationsAnalyticsUserArtifact[]> ReadUsersAsync(string path, IReadOnlyCollection<string> uids,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var users = new List<OperationsAnalyticsUserArtifact>(uids.Count);
        foreach (var bucket in uids.GroupBy(uid => long.Parse(uid, CultureInfo.InvariantCulture) % 256))
        {
            var wanted = bucket.ToHashSet(StringComparer.Ordinal);
            var entry = "users/" + bucket.Key.ToString("x2", CultureInfo.InvariantCulture) + ".json";
            var records = await ReadEntryAsync<OperationsAnalyticsUserArtifact[]>(archive, entry, cancellationToken);
            users.AddRange((records ?? []).Where(record => record?.Detail is { } detail && wanted.Contains(detail.Uid)));
        }
        return users.ToArray();
    }

    private static async Task<T?> ReadEntryAsync<T>(ZipArchive archive, string entryName, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(entryName);
        if (entry is null)
        {
            return default;
        }
        await using var content = entry.Open();
        return await JsonSerializer.DeserializeAsync<T>(content, WorkerProtocol.JsonOptions, cancellationToken);
    }

    internal static bool Matches(OperationsAnalyticsReport report, OperationsAnalyticsReportInput input) =>
        report.SchemaVersion == OperationsAnalyticsReport.CURRENT_SCHEMA_VERSION && report.ReportId == input.ReportId &&
        report.Fingerprint == input.Fingerprint && report.TimeZone == input.TimeZone &&
        report.Query.StartDate == input.Query.StartDate && report.Query.EndDate == input.Query.EndDate &&
        report.Query.Parameters == input.Query.Parameters && report.FromUtc == input.FromUtc && report.ToUtc == input.ToUtc &&
        (input.Query.Parameters is null || report.ActivityInsights is not null) &&
        report.Query.RoomIds.SequenceEqual(input.Query.RoomIds, StringComparer.Ordinal) &&
        report.Coverage.IndexedSessions == input.Coverage.IndexedSessions && report.Coverage.SelectedSessions == input.Coverage.SelectedSessions &&
        report.Coverage.PendingSessions == input.Coverage.PendingSessions && report.Coverage.MissingSessions == input.Coverage.MissingSessions &&
        report.Coverage.FailedSessions == input.Coverage.FailedSessions && report.Coverage.SourceCount >= 0 &&
        report.Coverage.MissingSourceCount >= 0 && report.Coverage.MissingSourceCount <= report.Coverage.SourceCount &&
        report.Coverage.CoverageGaps >= 0;
}
