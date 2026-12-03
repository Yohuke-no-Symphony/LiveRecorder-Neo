using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Library;

namespace Yohuke.LiveRecorder.Infrastructure.Storage;

internal static class SessionArchiveMetadata
{
    internal static async Task CompleteAsync(BroadcastSession session, IReadOnlyList<RecordingSegment> segments,
        string recordsRoot, EventArchiveReader reader, CancellationToken cancellationToken, bool preserveMediaTimeline = true)
    {
        if (session.EndedAtUtc is not { } end)
        {
            return;
        }

        var duration = Math.Max(session.ArchiveDurationMs ?? 0, (end - session.StartedAtUtc).TotalMilliseconds);
        if (session.ArchiveState != SessionArchiveState.Purged)
        {
            var available = false;
            var sources = session.EventSources.Count > 0 ? session.EventSources : [new() { DirectoryPath = session.DirectoryPath }];
            foreach (var source in sources.Where(source => !string.IsNullOrWhiteSpace(source.DirectoryPath)))
            {
                var directory = MediaPaths.Resolve(recordsRoot, Path.Combine(source.DirectoryPath, "弹幕"));
                await using var snapshot = await reader.OpenSnapshotAsync(directory, cancellationToken);
                if (snapshot is null || snapshot.Stream.Length > 0 && snapshot.Blocks.All(block => block.Count == 0))
                {
                    continue;
                }
                available = true;
                var endOffset = source.ToMs ?? double.PositiveInfinity;
                foreach (var block in snapshot.Blocks)
                {
                    if (block.MaxMs < source.FromMs || block.MinMs >= endOffset)
                    {
                        continue;
                    }
                    if (block.MaxMs < endOffset)
                    {
                        duration = Math.Max(duration, Math.BitIncrement(block.MaxMs + source.StartOffsetMs));
                        continue;
                    }
                    await foreach (var item in EventArchiveReader.ReadBlockAsync(snapshot, block, cancellationToken))
                    {
                        if (item.OffsetMs >= source.FromMs && item.OffsetMs < endOffset)
                        {
                            duration = Math.Max(duration, Math.BitIncrement(item.OffsetMs + source.StartOffsetMs));
                        }
                    }
                }
            }
            if (session.ArchiveState == SessionArchiveState.Legacy)
            {
                session.ArchiveState = available ? SessionArchiveState.Available
                    : session.HasDanmu ? SessionArchiveState.Missing : SessionArchiveState.NotCaptured;
            }
        }

        session.ArchiveDurationMs = duration;
        if (session.Lifecycle?.SupportsIndependentCapture == true && session.ArchiveState == SessionArchiveState.Available)
        {
            session.ArchiveAnalysisDurationMs = duration;
            session.ArchiveAnalysisGaps = [];
        }
        else if (preserveMediaTimeline && session.MediaState == SessionMediaState.Available)
        {
            var timeline = SessionTimeline.Build(session,
                segments.Where(segment => segment.Revision == session.MediaRevision), end);
            session.ArchiveAnalysisDurationMs = timeline.DurationMs;
            session.ArchiveAnalysisGaps = timeline.Gaps.Select(gap => new SessionArchiveGap
                { StartMs = gap.StartMs, EndMs = gap.EndMs }).ToList();
        }
    }

    internal static IEnumerable<string> SourceDirectories(BroadcastSession session)
    {
        if (session.ArchiveState == SessionArchiveState.Purged)
        {
            return [];
        }
        return session.EventSources.Count == 0 ? [session.DirectoryPath]
            : session.EventSources.Select(source => source.DirectoryPath).Where(directory => !string.IsNullOrWhiteSpace(directory));
    }
}
