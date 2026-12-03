using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Recording.Contracts;
using Yohuke.LiveRecorder.Recording.Tests;
using Yohuke.LiveRecorder.Recording.Worker.Capture;
using Xunit;

namespace Yohuke.LiveRecorder.Recording.Worker.Tests;

/// <summary>验证本场媒体模式切换时逻辑身份、事件连接与真实时间轴的连续性。</summary>
public sealed class RecordingLiveCaptureSwitchTests
{
    [Fact]
    public async Task SwitchesBothDirectionsWithoutReconnectingOrLosingDelayedEvents()
    {
        using var fixture = new RecordingWorkerFixture();
        using var spool = fixture.Spool();
        var assignment = fixture.Assignment with { CaptureMode = RecordingCaptureMode.DataOnly };
        spool.SaveAssignment(assignment, fixture.DirectoryPath);
        var clock = new ManualRecordingTimeProvider();
        var origin = clock.GetUtcNow().UtcDateTime;
        var source = new RecordingTestCaptureSource();
        var recorder = new RecordingTestRecorder();
        using var stopping = new CancellationTokenSource();
        using var runner = new RecordingRoomRunner(assignment, spool, source, _ => recorder,
            () => fixture.Configuration, clock, _ => { }, stopping.Token);
        runner.Start();
        try
        {
            await source.EventsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromSeconds(1));
            await source.EmitEventAsync(Event("first", clock.GetUtcNow().UtcDateTime));
            clock.Advance(TimeSpan.FromSeconds(9));
            runner.Update(assignment with { CaptureMode = RecordingCaptureMode.Video, ConfigurationRevision = 2 });
            await recorder.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await source.EmitEventAsync(Event("delayed", clock.GetUtcNow().UtcDateTime, origin.AddSeconds(5)));
            clock.Advance(TimeSpan.FromSeconds(20));
            runner.Update(assignment with { ConfigurationRevision = 3 });
            await recorder.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitAsync(() => spool.Sessions().Count == 3 && spool.Sessions().Count(row => row.State.Descriptor.IsClosed) == 2);
            await source.EmitEventAsync(Event("last", clock.GetUtcNow().UtcDateTime));
            runner.Update(assignment with { ConfigurationRevision = 4, Enabled = false, EndBroadcastOnStop = true });
            await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));

            var captures = spool.Sessions().OrderBy(row => row.State.Descriptor.StartedAtUtc).ToArray();
            Assert.Equal(3, captures.Length);
            Assert.Equal(new[] { RecordingCaptureMode.DataOnly, RecordingCaptureMode.Video, RecordingCaptureMode.DataOnly },
                captures.Select(row => row.State.Descriptor.CaptureMode));
            Assert.All(captures, capture =>
            {
                Assert.Equal(captures[0].State.Descriptor.SessionId, capture.State.Descriptor.LogicalSessionId);
                Assert.Equal(origin, capture.State.Descriptor.LogicalStartedAtUtc);
                Assert.Equal(origin, capture.State.Descriptor.EventOffsetOriginUtc);
                Assert.True(capture.State.Descriptor.IsClosed);
                Assert.True(capture.State.Descriptor.Lifecycle!.SupportsIndependentCapture);
            });
            using var reader = new EventArchiveReader();
            var events = new List<RecordedEventEnvelope>();
            foreach (var capture in captures)
            {
                events.AddRange((await reader.ReadAsync(Path.Combine(capture.DirectoryPath, "弹幕"), 0, 100000, null, null, 100)).Items);
            }
            Assert.Equal(new[] { "first", "delayed", "last" }, events.Select(row => row.EventId));
            Assert.Equal(new[] { 1000d, 5000d, 30000d }, events.Select(row => row.OffsetMs));
            Assert.Equal(1, source.Subscriptions);
        }
        finally
        {
            await stopping.CancelAsync();
            await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task VideoResolutionAndMediaTimeoutCannotEndHealthyEventCollection()
    {
        using var fixture = new RecordingWorkerFixture();
        using var spool = fixture.Spool();
        var assignment = fixture.Assignment with { RecordingTimeoutMinutes = 1 };
        spool.SaveAssignment(assignment, fixture.DirectoryPath);
        var clock = new ManualRecordingTimeProvider();
        var source = new RecordingTestCaptureSource { StreamFailure = new HttpRequestException("No video source.") };
        var recorder = new RecordingSilentRecorder();
        using var stopping = new CancellationTokenSource();
        using var runner = new RecordingRoomRunner(assignment, spool, source, _ => recorder,
            () => fixture.Configuration, clock, _ => { }, stopping.Token);
        runner.Start();
        try
        {
            await source.EventsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await source.EmitEventAsync(Event("before", clock.GetUtcNow().UtcDateTime));
            var id = Assert.Single(spool.Sessions()).State.Descriptor.SessionId;
            await WaitAsync(() => runner.Snapshot().State == "Retrying");
            clock.Advance(TimeSpan.FromMinutes(2));
            await source.EmitEventAsync(Event("after", clock.GetUtcNow().UtcDateTime));
            await WaitAsync(() => Assert.Single(spool.Sessions()).State.Events?.ThroughSequence == 2);
            var current = Assert.Single(spool.Sessions());
            Assert.Equal(id, current.State.Descriptor.SessionId);
            Assert.False(current.State.Descriptor.IsClosed);
            Assert.False(current.State.Descriptor.Lifecycle!.MediaTimeoutEnabled);
            Assert.Equal(RecordingSessionEndReason.None, current.State.Descriptor.Lifecycle.EndReason);
            Assert.False(recorder.Started.Task.IsCompleted);
            Assert.Equal(1, source.Subscriptions);
        }
        finally
        {
            await stopping.CancelAsync();
            await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task RecoveredModeChangeKeepsLogicalStartAndClosesPreviousPhysicalCapture()
    {
        using var fixture = new RecordingWorkerFixture();
        using var spool = fixture.Spool();
        var assignment = fixture.Assignment with { CaptureMode = RecordingCaptureMode.DataOnly };
        spool.SaveAssignment(assignment, fixture.DirectoryPath);
        var clock = new ManualRecordingTimeProvider();
        var origin = clock.GetUtcNow().UtcDateTime.AddMinutes(-10);
        var old = spool.CreateSession(assignment, new()
        {
            SessionId = "old-video", LogicalSessionId = "logical", LogicalStartedAtUtc = origin,
            EventOffsetOriginUtc = origin, RoomId = assignment.RoomId, StartedAtUtc = origin,
            CaptureMode = RecordingCaptureMode.Video, HasDanmu = true,
            Lifecycle = new() { SupportsIndependentCapture = true, MediaTimeoutEnabled = false, LastObservedIsLive = true }
        }, fixture.DirectoryPath);
        var source = new RecordingTestCaptureSource();
        using var stopping = new CancellationTokenSource();
        using var runner = new RecordingRoomRunner(assignment, spool, source, _ => new RecordingSilentRecorder(),
            () => fixture.Configuration, clock, _ => { }, stopping.Token);
        runner.Start();
        try
        {
            await source.EventsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitAsync(() => spool.Sessions().Count == 2);
            var active = Assert.Single(spool.Sessions(), row => row.State.Descriptor.SessionId != old.State.Descriptor.SessionId);
            Assert.Equal("logical", active.State.Descriptor.LogicalSessionId);
            Assert.Equal(origin, active.State.Descriptor.LogicalStartedAtUtc);
            Assert.Equal(origin, active.State.Descriptor.EventOffsetOriginUtc);
            Assert.True(Assert.Single(spool.Sessions(), row => row.State.Descriptor.SessionId == "old-video").State.Descriptor.IsClosed);
            Assert.Equal(RecordingCaptureMode.DataOnly, active.State.Descriptor.CaptureMode);
        }
        finally
        {
            await stopping.CancelAsync();
            await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task EventArchiveCanPauseAndResumeWithoutCreatingDuplicateRows()
    {
        using var fixture = new RecordingWorkerFixture();
        using var spool = fixture.Spool();
        var capture = fixture.Session(spool);
        await using (var sink = new RecordingEventArchiveSink(spool))
        {
            await sink.SwitchAsync(capture, true, default);
            await sink.WriteAsync(Event("before", capture.State.Descriptor.StartedAtUtc.AddSeconds(1)), default);
            await sink.SwitchAsync(capture, false, default);
            await sink.WriteAsync(Event("ignored", capture.State.Descriptor.StartedAtUtc.AddSeconds(2)), default);
            await sink.SwitchAsync(capture, true, default);
            await sink.WriteAsync(Event("after", capture.State.Descriptor.StartedAtUtc.AddSeconds(3)), default);
        }
        using var reader = new EventArchiveReader();
        var result = await reader.ReadAsync(Path.Combine(capture.DirectoryPath, "弹幕"), 0, 10000, null, null, 100);
        Assert.Equal(new[] { "before", "after" }, result.Items.Select(row => row.EventId));
        Assert.Equal(new[] { 1L, 2L }, result.Items.Select(row => row.Sequence));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task ExplicitTargetStopEndsLogicalBroadcastWhileWorkerStopsAndLegacyAssignmentsRemainResumable(bool? endBroadcast)
    {
        using var fixture = new RecordingWorkerFixture();
        using var spool = fixture.Spool();
        var assignment = fixture.Assignment with { CaptureMode = RecordingCaptureMode.DataOnly };
        spool.SaveAssignment(assignment, fixture.DirectoryPath);
        var source = new RecordingTestCaptureSource();
        using var runner = new RecordingRoomRunner(assignment, spool, source, _ => new RecordingSilentRecorder(),
            () => fixture.Configuration, TimeProvider.System, _ => { }, CancellationToken.None);
        runner.Start();
        await source.EventsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopped = assignment with { ConfigurationRevision = 2, Enabled = false, EndBroadcastOnStop = endBroadcast };
        spool.SaveAssignment(stopped, fixture.DirectoryPath);
        runner.Update(stopped);
        await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        var capture = Assert.Single(spool.Sessions());
        Assert.True(capture.State.Descriptor.IsClosed);
        var expected = endBroadcast == true ? RecordingSessionEndReason.MonitoringStopped : RecordingSessionEndReason.None;
        Assert.Equal(expected, capture.State.Descriptor.Lifecycle!.EndReason);
        Assert.Equal(expected, Assert.Single(spool.Assignments()).LastContinuation!.Lifecycle.EndReason);
    }

    private static RecordedEventEnvelope Event(string id, DateTime received, DateTime? source = null) =>
        new() { EventId = id, Kind = "Danmu", Text = id, ReceivedAtUtc = received, SourceTimeUtc = source };

    private static async Task WaitAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
