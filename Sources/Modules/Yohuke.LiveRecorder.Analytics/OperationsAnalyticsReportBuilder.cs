using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>逐场消费不可变索引，在报表范围内重新计算去重用户及价值流。</summary>
public sealed class OperationsAnalyticsReportBuilder
{
    /// <summary>验证各索引版本，返回汇总、精确房间组合及按 UID 的私有明细。</summary>
    public async Task<OperationsAnalyticsReportData> BuildAsync(OperationsAnalyticsReportInput input,
        Func<OperationsAnalyticsReportSource, CancellationToken, Task<OperationsAnalyticsIndex>> readIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(readIndex);
        cancellationToken.ThrowIfCancellationRequested();

        var rooms = RequireRooms(input);
        var aggregation = new OperationsAnalyticsReportAggregation(input, rooms);
        var includedSessions = new HashSet<string>(StringComparer.Ordinal);
        var sourceCount = 0;
        var missingSourceCount = 0;
        var coverageGaps = 0;
        foreach (var source in input.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!includedSessions.Add(source.SessionId))
            {
                throw new InvalidDataException("A session index appears more than once in the report.");
            }

            var index = await readIndex(source, cancellationToken);
            if (index.SchemaVersion != OperationsAnalyticsIndex.CURRENT_SCHEMA_VERSION ||
                index.SessionId != source.SessionId || index.Fingerprint != source.Fingerprint ||
                index.TimeZone != input.TimeZone || !rooms.TryGetValue(index.RoomId, out var room))
            {
                throw new InvalidDataException("The index does not match the fixed report input.");
            }

            sourceCount = checked(sourceCount + index.SourceCount);
            missingSourceCount = checked(missingSourceCount + index.MissingSourceCount);
            coverageGaps = checked(coverageGaps + index.CoverageGaps);
            foreach (var row in index.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.Date >= input.Query.StartDate && row.Date <= input.Query.EndDate)
                {
                    aggregation.Add(room, index, row);
                }
            }
        }

        var coverage = input.Coverage with
        {
            SourceCount = sourceCount,
            MissingSourceCount = missingSourceCount,
            CoverageGaps = coverageGaps
        };
        return aggregation.Build(coverage, cancellationToken);
    }

    private static Dictionary<long, OperationsAnalyticsRoom> RequireRooms(OperationsAnalyticsReportInput input)
    {
        if (input.Query.EndDate < input.Query.StartDate || input.Rooms.Length == 0 ||
            input.Query.RoomIds.Count != input.Rooms.Length ||
            !input.Query.RoomIds.ToHashSet(StringComparer.Ordinal).SetEquals(input.Rooms.Select(room => room.Id)))
        {
            throw new InvalidDataException("The selection does not match the fixed report scope.");
        }

        var rooms = new Dictionary<long, OperationsAnalyticsRoom>();
        foreach (var room in input.Rooms)
        {
            if (!long.TryParse(room.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var roomId) ||
                roomId <= 0 || !rooms.TryAdd(roomId, room))
            {
                throw new InvalidDataException("The report contains an invalid or duplicate room ID.");
            }
        }
        return rooms;
    }
}
