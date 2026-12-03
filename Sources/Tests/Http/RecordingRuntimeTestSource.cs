using Yohuke.LiveRecorder.Application.Bilibili;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Recording.Contracts;
using Yohuke.LiveRecorder.Recording.Worker.Capture;

namespace Yohuke.LiveRecorder.Http.Tests;

internal sealed class RecordingRuntimeTestSource(bool includePaidEvents = false) : IRecordingCaptureSource
{
    private readonly DateTime liveStartedAtUtc = DateTime.UtcNow.AddMinutes(-1);
    private long eventId;
    private int subscriptions;
    internal int Subscriptions => Volatile.Read(ref subscriptions);

    public Task<LiveRoomSnapshot> GetRoomAsync(RecordingAssignment assignment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new LiveRoomSnapshot(assignment.RoomId, 901, "Worker HTTP 测试", "", "远端录像中播放", "", true, liveStartedAtUtc));
    }

    public Task<LiveStreamDescriptor> ResolveStreamAsync(RecordingAssignment assignment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new LiveStreamDescriptor("https://recording-fixture.invalid/live.flv", new Dictionary<string, string>(), 10000, "avc", "flv"));
    }

    public async Task SubscribeEventsAsync(RecordingAssignment assignment, Func<RecordedEventEnvelope, CancellationToken, Task> onEvent, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref subscriptions);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = DateTime.UtcNow;
            var sequence = Interlocked.Increment(ref eventId);
            var (kind, command) = (includePaidEvents ? sequence % 3 : 0) switch
            {
                1 => ("SuperChat", "SUPER_CHAT_MESSAGE"),
                2 => ("Guard", "GUARD_BUY"),
                _ => ("Danmu", "DANMU_MSG")
            };
            await onEvent(new()
            {
                EventId = "recording-http-" + sequence,
                ReceivedAtUtc = now,
                SourceTimeUtc = now,
                UserId = "901",
                UserName = "远端观众",
                Text = "录像 Worker 弹幕",
                Kind = kind,
                Command = command
            }, cancellationToken);
            await Task.Delay(100, cancellationToken);
        }
    }
}
