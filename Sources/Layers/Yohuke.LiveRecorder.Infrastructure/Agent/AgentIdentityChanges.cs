using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

/// <summary>合并主播目录和归档提交通知，供身份索引优先更新。</summary>
public sealed class AgentIdentityChanges
{
    private readonly ConcurrentDictionary<(string Kind, string Id), byte> pending = new();
    private readonly Channel<(string Kind, string Id)> queue = Channel.CreateBounded<(string, string)>(1024);

    /// <summary>登记已提交的场次或主播目录变化。</summary>
    public void Notify(string kind, string id)
    {
        if (kind == "archive")
        {
            kind = "session";
        }
        if (kind is not ("streamer" or "session") || !pending.TryAdd((kind, id), 0))
        {
            return;
        }
        if (!queue.Writer.TryWrite((kind, id)))
        {
            pending.TryRemove((kind, id), out _);
        }
    }

    internal async ValueTask<(string Kind, string Id)> NextAsync(CancellationToken ct)
    {
        var change = await queue.Reader.ReadAsync(ct);
        pending.TryRemove(change, out _);
        return change;
    }
}
