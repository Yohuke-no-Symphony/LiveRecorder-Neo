using MongoDB.Bson;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

public sealed partial class PlatformCollectionService
{
    private async Task<(PlatformCollectionKindStatus Status, DateTime? FinishedAtUtc)> ReadJobStatusAsync(
        PlatformCollectionJob job, CancellationToken ct)
    {
        if (job.Kind == VIDEO_DIRECTORY && job.State == "Completed" && job.DirectoryComplete)
        {
            var row = await Jobs.Aggregate<BsonDocument>(TaskHistoryProjection.VideoBatchStatus(job.Id))
                .FirstOrDefaultAsync(ct);
            if (row is not null)
            {
                var state = row["State"].AsString;
                var active = state is "Queued" or "Running";
                var error = row.GetValue("Error", BsonNull.Value);
                var due = active ? ReadDate(row, "DueAtUtc") ?? job.PublishedAtUtc : null;
                return (new(job.Kind, state, due, ReadDate(row, "ObservedAtUtc"), error.IsString ? error.AsString : null),
                    active ? null : ReadDate(row, "FinishedAtUtc"));
            }
        }
        return (new(job.Kind, job.State, job.IsActive ? job.DueAtUtc : null, job.ObservedAtUtc, job.Error), job.FinishedAtUtc);
    }

    private static DateTime? ReadDate(BsonDocument row, string name) =>
        row.GetValue(name, BsonNull.Value) is BsonDateTime date ? date.ToUniversalTime() : null;
}
