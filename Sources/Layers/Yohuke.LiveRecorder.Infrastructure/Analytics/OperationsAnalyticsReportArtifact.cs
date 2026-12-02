using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal static class OperationsAnalyticsReportArtifact
{
    private const int USER_BUCKETS = 256;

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
        foreach (var bucket in uids.GroupBy(uid => long.Parse(uid, CultureInfo.InvariantCulture) % USER_BUCKETS))
        {
            var wanted = bucket.ToHashSet(StringComparer.Ordinal);
            var entry = UserEntryName(bucket.Key);
            var records = await ReadEntryAsync<OperationsAnalyticsUserArtifact[]>(archive, entry, cancellationToken);
            users.AddRange((records ?? []).Where(record => record?.Detail is { } detail && wanted.Contains(detail.Uid)));
        }
        return users.ToArray();
    }

    internal static async Task<OperationsAnalyticsUserArtifact?> ReadReportSubjectAsync(string path, string uid, long? count,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var entries = archive.Entries.Where(entry => entry.FullName.StartsWith("users/", StringComparison.Ordinal)).Take(2).ToArray();
        if (count == 0 && entries.Length == 0)
        {
            return null;
        }
        if (count == 1 && entries.Length == 1 && long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
            entries[0].FullName == UserEntryName(value % USER_BUCKETS))
        {
            var users = await ReadEntryAsync<OperationsAnalyticsUserArtifact[]>(archive, entries[0].FullName, cancellationToken);
            if (users is [{ Detail.Uid: var storedUid }] && storedUid == uid)
            {
                return users[0];
            }
        }
        throw new InvalidDataException("The user shard does not match the report subject.");
    }

    private static string UserEntryName(long bucket) => "users/" + bucket.ToString("x2", CultureInfo.InvariantCulture) + ".json";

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
        report.Fingerprint == input.Fingerprint && report.TimeZone == input.TimeZone && report.Query is { } query &&
        query.StartDate == input.Query.StartDate && query.EndDate == input.Query.EndDate && query.Uid == input.Query.Uid &&
        query.Parameters == input.Query.Parameters && report.FromUtc == input.FromUtc && report.ToUtc == input.ToUtc &&
        (query.Uid is not null || input.Query.Parameters is null || report.ActivityInsights is not null) &&
        query.RoomIds is { } roomIds && roomIds.SequenceEqual(input.Query.RoomIds, StringComparer.Ordinal) &&
        report.Coverage is { } coverage && coverage.IndexedSessions == input.Coverage.IndexedSessions &&
        coverage.SelectedSessions == input.Coverage.SelectedSessions && coverage.PendingSessions == input.Coverage.PendingSessions &&
        coverage.MissingSessions == input.Coverage.MissingSessions && coverage.FailedSessions == input.Coverage.FailedSessions &&
        coverage.SourceCount >= 0 && coverage.MissingSourceCount >= 0 && coverage.MissingSourceCount <= coverage.SourceCount &&
        coverage.CoverageGaps >= 0;
}
