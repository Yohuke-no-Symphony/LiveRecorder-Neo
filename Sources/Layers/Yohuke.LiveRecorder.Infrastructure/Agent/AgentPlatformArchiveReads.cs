using System.Globalization;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Infrastructure.DataCollection;
using Yohuke.LiveRecorder.Infrastructure.Library;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentPlatformArchiveReads(PlatformArchiveService archives, SessionArchiveService liveArchives)
{
    internal async Task<JsonNode> StreamersAsync(AgentToolArguments args, CancellationToken ct)
    {
        var query = args.Text("query") ?? "";
        var items = (await liveArchives.GetStreamersAsync(ct)).Where(item => item.Id == query ||
            item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Uid.ToString(CultureInfo.InvariantCulture) == query)
            .Select(item => new
            {
                StreamerId = item.Id, StreamerUid = item.Uid.ToString(CultureInfo.InvariantCulture),
                RoomId = item.RoomId.ToString(CultureInfo.InvariantCulture), item.Name, Url = Link(item.Id, "audience")
            }).ToArray();
        return AgentRecordingReads.Json(AgentToolPage.Slice(items, args.Page()));
    }

    internal async Task<JsonNode> ReadAsync(AgentToolArguments args, DateTime asOfUtc, CancellationToken ct)
    {
        var streamerId = args.Required("streamerId");
        var kind = args.Required("kind");
        var bvid = args.Text("bvid");
        var page = args.Page();
        var snapshotId = args.Text("snapshotId");
        var before = args.Text("beforeId");
        var after = args.Text("afterId");
        object data;
        if (snapshotId is not null && kind is "guards" or "medals" && !args.HasAny("beforeId", "afterId", "fromUtc", "toUtc", "bvid"))
        {
            data = await archives.AudienceAsync(streamerId, kind, snapshotId, page, asOfUtc, ct);
        }
        else if (snapshotId is null && kind == "directory" && !args.HasAny("beforeId", "afterId", "fromUtc", "toUtc", "bvid"))
        {
            data = await archives.VideosAsync(streamerId, page, asOfUtc, ct, showCurrentState: false);
        }
        else if (snapshotId is null && before is not null && after is not null && !args.HasAny("fromUtc", "toUtc", "page"))
        {
            data = await archives.CompareAsync(streamerId, kind, bvid, before, after, asOfUtc, ct);
        }
        else if (!args.HasAny("snapshotId", "beforeId", "afterId"))
        {
            data = await archives.ReadAsync(streamerId, kind, bvid, args.Utc("fromUtc"), args.Utc("toUtc"), page, asOfUtc, ct);
        }
        else
        {
            throw AgentToolArguments.Invalid();
        }
        return AgentRecordingReads.Json(new
        {
            streamerId, kind, bvid, asOfUtc, Data = data,
            Url = Link(streamerId, kind is "directory" or "videos" ? "videos" : kind == "guards" ? "guards" : "audience")
        });
    }

    private static string Link(string streamerId, string section) => $"/archives/streamers/{Uri.EscapeDataString(streamerId)}/{section}";
}
