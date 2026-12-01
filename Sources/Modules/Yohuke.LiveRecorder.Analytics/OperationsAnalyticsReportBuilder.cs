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
        var uid = input.Query.Uid;
        if (uid is not null &&
            (!long.TryParse(uid, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedUid) ||
             parsedUid <= 0 || parsedUid.ToString(CultureInfo.InvariantCulture) != uid))
        {
            throw new InvalidDataException("The selection contains an invalid audience UID.");
        }
        var zone = TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone);
        var (fromUtc, toUtc) = OperationsAnalyticsCalendar.RangeUtc(input);
        var dayStartMinute = input.Query.Parameters?.OperatingDayStartMinute ?? 0;
        var aggregation = new OperationsAnalyticsReportAggregation(input, rooms, zone);
        var includedSessions = new HashSet<string>(StringComparer.Ordinal);
        var pending = new PriorityQueue<OperationsAnalyticsReportCursor, DateTime>();
        var messages = new List<OperationsAnalyticsActivityEvent>();
        var sourceCount = 0;
        var missingSourceCount = 0;
        var coverageGaps = 0;
        foreach (var source in input.Sources.OrderBy(source => source.StartedAtUtc).ThenBy(source => source.Id, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!includedSessions.Add(source.SessionId))
            {
                throw new InvalidDataException("A session index appears more than once in the report.");
            }

            var earliestMinute = source.StartedAtUtc is { } start
                ? new DateTime(start.Ticks - start.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc)
                : DateTime.MinValue;
            DrainBefore(earliestMinute);

            var index = await readIndex(source, cancellationToken);
            if (index.SchemaVersion != OperationsAnalyticsIndex.CURRENT_SCHEMA_VERSION ||
                index.SessionId != source.SessionId || index.Fingerprint != source.Fingerprint ||
                index.TimeZone != input.TimeZone || !rooms.TryGetValue(index.RoomId, out var room) ||
                source.StartedAtUtc is not null && source.StartedAtUtc != index.StartedAtUtc)
            {
                throw new InvalidDataException("The index does not match the fixed report input.");
            }

            sourceCount = checked(sourceCount + index.SourceCount);
            missingSourceCount = checked(missingSourceCount + index.MissingSourceCount);
            coverageGaps = checked(coverageGaps + index.CoverageGaps);
            if (index.Rows.Count == 0)
            {
                continue;
            }
            if (index.Rows[0].MinuteStartUtc is null && input.Query.Parameters is null && source.StartedAtUtc is null)
            {
                foreach (var row in index.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (row.Date >= input.Query.StartDate && row.Date <= input.Query.EndDate && (uid is null || row.UserId == uid))
                    {
                        aggregation.Add(room, index, row, row.Date, null);
                    }
                }
                continue;
            }
            var cursor = new OperationsAnalyticsReportCursor(index, room);
            if (cursor.Minute < earliestMinute)
            {
                throw new InvalidDataException("The index contains events before the fixed session start.");
            }
            pending.Enqueue(cursor, cursor.Minute);
        }
        DrainBefore(DateTime.MaxValue);

        var coverage = input.Coverage with
        {
            SourceCount = sourceCount,
            MissingSourceCount = missingSourceCount,
            CoverageGaps = coverageGaps
        };
        return aggregation.Build(coverage, cancellationToken);

        void DrainBefore(DateTime boundary)
        {
            while (pending.TryPeek(out _, out var minute) && minute < boundary)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (minute < fromUtc || minute >= toUtc)
                {
                    Advance(pending.Dequeue(), minute);
                    continue;
                }

                var date = OperationsAnalyticsCalendar.GetOperatingDate(minute, zone, dayStartMinute);
                var hour = TimeZoneInfo.ConvertTimeFromUtc(minute, zone).Hour;
                while (pending.TryPeek(out _, out var nextMinute) && nextMinute == minute)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var cursor = pending.Dequeue();
                    if (uid is null || cursor.Row.UserId == uid)
                    {
                        aggregation.Add(cursor.Room, cursor.Index, cursor.Row, date, hour);
                        aggregation.AddMinuteMessages(cursor, date, hour, messages, cancellationToken);
                    }
                    Advance(cursor, minute);
                }
                aggregation.AddOrderedMessages(messages, cancellationToken);
                messages.Clear();
            }
        }

        void Advance(OperationsAnalyticsReportCursor cursor, DateTime minute)
        {
            if (cursor.Advance(minute))
            {
                pending.Enqueue(cursor, cursor.Minute);
            }
        }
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
