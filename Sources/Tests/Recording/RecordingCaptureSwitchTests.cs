using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Recording.Contracts;
using Xunit;

namespace Yohuke.LiveRecorder.Recording.Tests;

/// <summary>验证媒体与直播数据互不阻塞，且中途切换不拆分逻辑场次。</summary>
public sealed class RecordingCaptureSwitchTests
{
    [RecordingFact]
    public async Task PausingVideoKeepsEventConnectionAndLeavesARealMediaGapWhenResumed()
    {
        await using var fixture = await RecordingFixture.CreateAsync(45);
        var (target, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForVideoAsync(fixture, room, 1);
        var original = Assert.Single(await fixture.SessionsAsync());
        var path = EventsPath(fixture, original);
        await RecordingFixture.WaitUntilAsync(async () => await EventCountAsync(path) > 1, "archive events before video pauses");

        await UpdateAsync(fixture, target.Id, Builders<Streamer>.Update.Set(value => value.CaptureMode, RecordingCaptureMode.DataOnly));
        await RecordingFixture.WaitUntilAsync(async () => room.ActiveStreams == 0 && (await fixture.SegmentsAsync()).All(value => value.IsClosed),
            "closed media attempt, leaving the archive connected");
        Assert.Equal(1, room.ActiveSubscriptions);
        Assert.Equal(1, room.Subscriptions);
        var whilePaused = await EventCountAsync(path);
        await RecordingFixture.WaitUntilAsync(async () => await EventCountAsync(path) > whilePaused + 4,
            "events keep writing in the media pause");
        var firstEnd = (await fixture.SegmentsAsync()).Max(value => value.StartOffsetMs + value.DurationMs);

        await UpdateAsync(fixture, target.Id, Builders<Streamer>.Update.Set(value => value.CaptureMode, RecordingCaptureMode.Video));
        await WaitForVideoAsync(fixture, room, 2);
        Assert.Equal(original.Id, Assert.Single(await fixture.SessionsAsync()).Id);
        Assert.Equal(1, room.Subscriptions);
        var resumed = (await fixture.SegmentsAsync()).MaxBy(value => value.StartOffsetMs)!;
        Assert.True(resumed.StartOffsetMs > firstEnd);
        Assert.Equal(original.Id, resumed.SessionId);

        await UpdateAsync(fixture, target.Id, Builders<Streamer>.Update.Set(value => value.Enabled, false));
        await RecordingFixture.WaitUntilAsync(async () => room.ActiveStreams == 0 && room.ActiveSubscriptions == 0 &&
            (await fixture.SessionsAsync()).All(value => value.State == "Completed"), "both streams seal the same archive");
        var completed = Assert.Single(await fixture.SessionsAsync());
        Assert.Equal(original.Id, completed.Id);
        Assert.Equal(RecordingSessionEndReason.MonitoringStopped, completed.Lifecycle!.EndReason);
        await fixture.AssertCommittedFilesAsync(true);
    }

    [RecordingFact]
    public async Task SwitchingEventArchivalKeepsTheMediaAttemptAndControlConnection()
    {
        await using var fixture = await RecordingFixture.CreateAsync(45);
        var (target, room) = await fixture.AddRoomAsync(100);
        await UpdateAsync(fixture, target.Id, Builders<Streamer>.Update.Set(value => value.RecordDanmu, false));
        await fixture.StartSupervisorAsync();
        await WaitForVideoAsync(fixture, room, 1);
        var original = Assert.Single(await fixture.SessionsAsync());
        var path = Path.Combine(fixture.StoragePath, original.DirectoryPath, "弹幕", "事件.jsonl");
        Assert.False(File.Exists(path));

        await UpdateAsync(fixture, target.Id, Builders<Streamer>.Update.Set(value => value.RecordDanmu, true));
        await RecordingFixture.WaitUntilAsync(async () => await EventCountAsync(path) >= 3, "event writer opens on the existing session");
        var segment = Assert.Single(await fixture.SegmentsAsync());

        await UpdateAsync(fixture, target.Id, Builders<Streamer>.Update.Set(value => value.RecordDanmu, false));
        await RecordingFixture.WaitUntilAsync(async () => (await fixture.SessionsAsync()).Single().Lifecycle?.MediaTimeoutEnabled == true,
            "event mode switches to media-only");
        var archived = await EventCountAsync(path);
        await Task.Delay(1200);
        Assert.Equal(archived, await EventCountAsync(path));
        Assert.Equal(1, room.Connections);
        Assert.Equal(1, room.Subscriptions);
        Assert.Equal(segment.Id, Assert.Single(await fixture.SegmentsAsync()).Id);
        Assert.Equal(original.Id, Assert.Single(await fixture.SessionsAsync()).Id);
        await fixture.StopSupervisorAsync();
        await fixture.AssertCommittedFilesAsync(true);
    }

    [RecordingFact]
    public async Task BothChannelsCanPublishEventsBeforeVideoHasAnyMedia()
    {
        await using var fixture = await RecordingFixture.CreateAsync(30);
        var (_, room) = await fixture.AddRoomAsync(100);
        room.StreamFailure = new HttpRequestException("The media source is unavailable.");
        await fixture.StartSupervisorAsync();
        await RecordingFixture.WaitUntilAsync(async () => room.ActiveSubscriptions == 1 && (await fixture.SessionsAsync()).Count == 1,
            "the archive publishes real events independently of the failing video");
        var original = Assert.Single(await fixture.SessionsAsync());
        Assert.Equal(SessionMediaState.None, original.MediaState);
        Assert.Equal(SessionArchiveState.Available, original.ArchiveState);
        Assert.Empty(await fixture.SegmentsAsync());
        var path = EventsPath(fixture, original);
        await RecordingFixture.WaitUntilAsync(async () => await EventCountAsync(path) > 1, "events are committed before video starts");

        room.StreamFailure = null;
        await RecordingFixture.WaitUntilAsync(async () => (await fixture.SessionsAsync()).Single().MediaState == SessionMediaState.Available &&
            (await fixture.SegmentsAsync()).Any(value => value.DurationMs > 1000), "valid video is published on the same session");
        Assert.Equal(original.Id, Assert.Single(await fixture.SessionsAsync()).Id);
        Assert.Equal(1, room.Subscriptions);
        Assert.All(await fixture.SegmentsAsync(), value => Assert.True(value.StartOffsetMs > 0));
        await fixture.StopSupervisorAsync();
        await fixture.AssertCommittedFilesAsync(true);
    }

    [RecordingFact]
    public async Task MixedCaptureKeepsEventsWhenAMediaAttemptTimesOut()
    {
        var clock = new ManualRecordingTimeProvider();
        await using var fixture = await RecordingFixture.CreateAsync(30, timeProvider: clock);
        var settings = await fixture.Settings.GetAsync();
        settings.StreamDisconnectTimeoutMinutes = 1;
        await fixture.Settings.SaveAsync(settings);
        var (_, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForVideoAsync(fixture, room, 1);
        var original = Assert.Single(await fixture.SessionsAsync());
        var segment = Assert.Single(await fixture.SegmentsAsync());
        room.PauseMedia();
        await room.MediaPaused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var path = EventsPath(fixture, original);
        var recorded = await EventCountAsync(path);

        clock.Advance(TimeSpan.FromMinutes(1));
        await RecordingFixture.WaitUntilAsync(async () =>
            (await fixture.SegmentsAsync()).Any(value => value.Id == segment.Id && value.IsClosed) &&
            await EventCountAsync(path) > recorded + 1, "timed out media closes while chat keeps collecting");
        Assert.Equal(1, room.ActiveSubscriptions);
        Assert.Equal(1, room.Subscriptions);
        var duringTimeout = Assert.Single(await fixture.SessionsAsync());
        Assert.Equal(original.Id, duringTimeout.Id);
        Assert.Null(duringTimeout.EndedAtUtc);
        Assert.Equal(RecordingSessionEndReason.None, duringTimeout.Lifecycle!.EndReason);
        room.ResumeMedia();
        await WaitForVideoAsync(fixture, room, 2);
        Assert.Equal(original.Id, Assert.Single(await fixture.SessionsAsync()).Id);
        await fixture.StopSupervisorAsync();
        await fixture.AssertCommittedFilesAsync(true);
    }

    private static Task UpdateAsync(RecordingFixture fixture, string id, UpdateDefinition<Streamer> update) =>
        fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(value => value.Id == id, update);

    private static string EventsPath(RecordingFixture fixture, BroadcastSession session) =>
        MediaPaths.Resolve(fixture.StoragePath, Path.Combine(Assert.Single(session.EventSources).DirectoryPath, "弹幕", "事件.jsonl"));

    private static async Task<int> EventCountAsync(string path)
    {
        if (!File.Exists(path))
        {
            return 0;
        }
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var count = 0;
        while (await reader.ReadLineAsync() is not null)
        {
            count++;
        }
        return count;
    }

    private static Task WaitForVideoAsync(RecordingFixture fixture, ControlledRoom room, int connections) =>
        RecordingFixture.WaitUntilAsync(async () => room.ActiveStreams == 1 && room.ActiveSubscriptions == 1 &&
            room.Connections == connections && (await fixture.SegmentsAsync()).Count(value => value.DurationMs > 1000) >= connections,
            "valid media is committed to a video segment");
}
