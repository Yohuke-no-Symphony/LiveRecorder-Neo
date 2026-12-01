using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application.Localization;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAudienceArchivePageBuilder(AiAudienceArchiveQuery query, string revision)
{
    private const int MAXIMUM_SCANNED_ROWS = 4096;
    private const int MAXIMUM_PAGE_CHARACTERS = 8192;

    private readonly List<AiAudienceEvidence> items = [];
    private readonly int cursor = query.Cursor ?? 0;
    private long position;
    private int scanned;
    private int characters;

    internal bool Skip(int count)
    {
        if (cursor - position < count)
        {
            return false;
        }
        position += count;
        return true;
    }

    internal bool Advance() => ++position > cursor;

    internal AiAudienceArchivePage? Collect(AiAudienceEvidence? item)
    {
        if (item is not null)
        {
            if (items.Count == query.Limit || characters + item.Text.Length > MAXIMUM_PAGE_CHARACTERS)
            {
                return Page(position - 1);
            }
            items.Add(item);
            characters += item.Text.Length;
        }
        return ++scanned >= MAXIMUM_SCANNED_ROWS ? Page(position) : null;
    }

    internal AiAudienceArchivePage? Continue() => position > cursor ? Page(position) : null;

    internal AiAudienceArchivePage Complete() => position < cursor
        ? new() { Error = nameof(MessageCode.REQUEST_INVALID) }
        : new() { Items = items, Revision = revision };

    private AiAudienceArchivePage Page(long next) => next is > int.MaxValue
        ? new() { Error = nameof(MessageCode.AI_SOURCE_UNAVAILABLE) }
        : new() { Items = items, NextCursor = (int)next, Revision = revision };
}
