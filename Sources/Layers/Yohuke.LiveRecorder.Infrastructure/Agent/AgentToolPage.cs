namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal static class AgentToolPage
{
    internal static object Slice<T>(IReadOnlyList<T> rows, int page)
    {
        const int size = AgentRecordingReads.PAGE_SIZE;
        return new { items = rows.Skip((page - 1) * size).Take(size), page, pageSize = size, total = rows.Count,
            nextPage = Next(page, size, rows.Count) };
    }

    internal static int? Next(int page, int size, long total) => (long)page * size < total ? page + 1 : null;
}
