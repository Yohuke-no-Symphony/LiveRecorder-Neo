using System.Text.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Recording.Contracts;
using Xunit;

namespace Yohuke.LiveRecorder.Recording.Tests;

/// <summary>验证持续拉流期间的下播检测、场次状态和采集任务生命周期。</summary>
public sealed class RecordingLiveStateTests
{
    /// <summary>仅数据房间在没有媒体分段时保存事件、封口并保留独立长度。</summary>
    [RecordingFact]
    public async Task DataOnlyRoomArchivesEventsAndCompletesWithoutOpeningMedia()
    {
        await using var fixture = await RecordingFixture.CreateAsync();
        var settings = await fixture.Settings.GetAsync();
        settings.SessionGraceMinutes = 0;
        settings.RecordDanmu = false;
        await fixture.Settings.SaveAsync(settings);
        var (target, room) = await fixture.AddRoomAsync(100);
        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(value => value.Id == target.Id,
            Builders<Streamer>.Update.Set(value => value.CaptureMode, RecordingCaptureMode.DataOnly));
        await fixture.StartSupervisorAsync();
        await RecordingFixture.WaitUntilAsync(async () => room.ActiveSubscriptions == 1 && (await fixture.SessionsAsync()).Count == 1,
            "event-only capture starts");

        room.IsLive = false;
        await WaitForStateAsync(fixture, room, "Completed");

        var session = Assert.Single(await fixture.SessionsAsync());
        Assert.Equal(RecordingCaptureMode.DataOnly, session.CaptureMode);
        Assert.Equal(SessionMediaState.None, session.MediaState);
        Assert.Equal(SessionArchiveState.Available, session.ArchiveState);
        Assert.True(session.ArchiveDurationMs > 0);
        Assert.Equal(session.ArchiveDurationMs, session.ArchiveAnalysisDurationMs);
        Assert.Equal(0, room.Connections);
        Assert.Empty(await fixture.SegmentsAsync());
        var archive = MediaPaths.Resolve(fixture.StoragePath, Path.Combine(Assert.Single(session.EventSources).DirectoryPath, "弹幕", "事件.jsonl"));
        Assert.Contains("弹幕", await File.ReadAllTextAsync(archive));
    }

    /// <summary>禁用房间后，已经停止采集的仅数据场次可以在直播仍在线时完成。</summary>
    [RecordingFact]
    public async Task DisabledDataOnlyRoomCompletesAfterEventCaptureDrains()
    {
        await using var fixture = await RecordingFixture.CreateAsync();
        var (target, room) = await fixture.AddRoomAsync(100);
        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(value => value.Id == target.Id,
            Builders<Streamer>.Update.Set(value => value.CaptureMode, RecordingCaptureMode.DataOnly));
        await fixture.StartSupervisorAsync();
        await RecordingFixture.WaitUntilAsync(async () => room.ActiveSubscriptions == 1 && (await fixture.SessionsAsync()).Count == 1,
            "event-only capture starts");

        await fixture.Context.Collection<Streamer>("streamers").UpdateOneAsync(value => value.Id == target.Id,
            Builders<Streamer>.Update.Set(value => value.Enabled, false));
        await WaitForStateAsync(fixture, room, "Completed");

        var session = Assert.Single(await fixture.SessionsAsync());
        Assert.True(room.IsLive);
        Assert.Equal(RecordingSessionEndReason.MonitoringStopped, session.Lifecycle!.EndReason);
        Assert.Equal(SessionArchiveState.Available, session.ArchiveState);
        Assert.Empty(await fixture.SegmentsAsync());
    }

    /// <summary>下播时主动关闭尚未断开的媒体和弹幕连接，并在宽限期同步等待状态。</summary>
    [RecordingFact]
    public async Task OfflineRoomStopsOpenStreamAndPersistsWaitingStateDuringGrace()
    {
        await using var fixture = await RecordingFixture.CreateAsync(30);
        var (target, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForMediaAsync(fixture, room);
        room.IsLive = false;

        await WaitForStateAsync(fixture, room, "Waiting");
        var session = Assert.Single(await fixture.SessionsAsync());
        Assert.Null(session.EndedAtUtc);
        var saved = await fixture.Context.Collection<Streamer>("streamers").Find(x => x.Id == target.Id).SingleAsync();
        Assert.False(saved.IsLive);
        Assert.Equal("Waiting", saved.State);
        Assert.Null(saved.Error);
        Assert.Null(saved.ErrorCode);
        Assert.Equal("Waiting", (await ReadManifestAsync(fixture, session)).Session.State);
        var bytes = room.ReadBytes;
        await Task.Delay(1200);
        Assert.Equal(bytes, room.ReadBytes);
        Assert.Equal(1, room.Connections);
        await fixture.AssertCommittedFilesAsync(true);
    }

    /// <summary>宽限期内即使平台开播时间改变，也复用逻辑场次并恢复录制。</summary>
    [RecordingFact]
    public async Task SameBroadcastResumesInExistingSessionDuringGrace()
    {
        await using var fixture = await RecordingFixture.CreateAsync(30);
        var (_, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForMediaAsync(fixture, room);
        var original = Assert.Single(await fixture.SessionsAsync());
        room.IsLive = false;
        await WaitForStateAsync(fixture, room, "Waiting");

        room.LiveStartedAtUtc = room.LiveStartedAtUtc.AddHours(1);
        room.IsLive = true;
        await RecordingFixture.WaitUntilAsync(async () => room.ActiveStreams == 1 && room.ActiveSubscriptions == 1 && room.Connections == 2 && (await fixture.SessionsAsync()).All(x => x.State == "Recording"), "same broadcast resumes after going offline", 10);
        var resumed = Assert.Single(await fixture.SessionsAsync());
        Assert.Equal(original.Id, resumed.Id);
        Assert.Null(resumed.EndedAtUtc);
        Assert.Equal("Recording", (await ReadManifestAsync(fixture, resumed)).Session.State);
        await fixture.StopSupervisorAsync();
        await fixture.AssertCommittedFilesAsync(true);
    }

    /// <summary>宽限期到期后结束场次，最终清单和媒体分段均已关闭。</summary>
    [RecordingFact]
    public async Task OfflineRoomCompletesSessionAfterGrace()
    {
        await using var fixture = await RecordingFixture.CreateAsync(30);
        var settings = await fixture.Settings.GetAsync();
        settings.SessionGraceMinutes = 0;
        await fixture.Settings.SaveAsync(settings);
        var (_, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForMediaAsync(fixture, room);
        room.IsLive = false;

        await WaitForStateAsync(fixture, room, "Completed");
        var session = Assert.Single(await fixture.SessionsAsync());
        Assert.NotNull(session.EndedAtUtc);
        Assert.True(session.EndedAtUtc >= session.LastMediaAtUtc);
        var manifest = await ReadManifestAsync(fixture, session);
        Assert.Equal("Completed", manifest.Session.State);
        Assert.Equal(session.EndedAtUtc, manifest.Session.EndedAtUtc);
        await fixture.AssertCommittedFilesAsync(true);
    }

    /// <summary>只改变平台开播时间不会结束仍然在线的逻辑直播。</summary>
    [RecordingFact]
    public async Task NewPlatformLiveTimeKeepsTheExistingLogicalSession()
    {
        await using var fixture = await RecordingFixture.CreateAsync(30);
        var (_, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForMediaAsync(fixture, room);
        var original = Assert.Single(await fixture.SessionsAsync());
        var queries = room.Queries;
        room.LiveStartedAtUtc = room.LiveStartedAtUtc.AddHours(1);

        await RecordingFixture.WaitUntilAsync(() => Task.FromResult(room.Queries >= queries + 2), "changed LiveTime is observed", 10);
        var current = Assert.Single(await fixture.SessionsAsync());
        Assert.Equal(original.Id, current.Id);
        Assert.Null(current.EndedAtUtc);
        Assert.Equal("Recording", current.State);
        Assert.Equal(1, room.Connections);
        await fixture.StopSupervisorAsync();
        await fixture.AssertCommittedFilesAsync(true);
    }

    /// <summary>直播状态接口暂时失败时继续当前有效录制，查询恢复后仍能检测下播。</summary>
    [RecordingFact]
    public async Task TransientRoomLookupFailureDoesNotInterruptActiveStream()
    {
        await using var fixture = await RecordingFixture.CreateAsync(30);
        var (target, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForMediaAsync(fixture, room);
        var queries = room.Queries;
        var bytes = room.ReadBytes;
        room.QueryFailure = new HttpRequestException("Temporary room lookup failure");

        await RecordingFixture.WaitUntilAsync(() => Task.FromResult(room.Queries >= queries + 2), "room lookup retries while the source stays connected", 10);
        Assert.Equal(1, room.ActiveStreams);
        Assert.Equal(1, room.Connections);
        Assert.True(room.ReadBytes > bytes);
        var saved = await fixture.Context.Collection<Streamer>("streamers").Find(x => x.Id == target.Id).SingleAsync();
        Assert.Equal("Recording", saved.State);
        Assert.Null(saved.Error);
        room.QueryFailure = null;
        room.IsLive = false;
        await WaitForStateAsync(fixture, room, "Waiting");
        await fixture.AssertCommittedFilesAsync(true);
    }

    /// <summary>媒体连接自然结束时取消尚未完成的状态查询，后续连接不被阻塞。</summary>
    [RecordingFact]
    public async Task StreamCompletionCancelsPendingRoomLookup()
    {
        await using var fixture = await RecordingFixture.CreateAsync(5);
        var (_, room) = await fixture.AddRoomAsync(100);
        room.DisconnectAfterMs = 2500;
        await fixture.StartSupervisorAsync();
        await RecordingFixture.WaitUntilAsync(() => Task.FromResult(room.ActiveStreams == 1), "first source connection opens");
        room.BlockNextQuery();
        await room.QueryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await RecordingFixture.WaitUntilAsync(async () => room.Connections >= 2 && (await fixture.SegmentsAsync()).Any(x => x.IsClosed), "source completion cancels the blocked query and allows reconnection", 10);
        Assert.False(room.ReleaseQuery.Task.IsCompleted);
        await fixture.StopSupervisorAsync();
        Assert.Equal(0, room.ActiveStreams);
        Assert.Equal(0, room.ActiveSubscriptions);
        await fixture.AssertCommittedFilesAsync(true);
    }

    /// <summary>等待状态已落盘但通知暂时失败时，后续轮询重新完成状态同步。</summary>
    [RecordingFact]
    public async Task OfflineStatePublicationRetriesAfterTransientFailure()
    {
        MongoContext? context = null;
        var waitingPublications = 0;
        var publisher = new CallbackRecordingPublisher(async (kind, id, token) =>
        {
            if (kind != "session")
            {
                return;
            }
            var session = await context!.Collection<BroadcastSession>("sessions").Find(x => x.Id == id).SingleAsync(token);
            if (session.State == "Waiting" && Interlocked.Increment(ref waitingPublications) == 1)
            {
                throw new IOException("Temporary session notification failure");
            }
        });
        await using var fixture = await RecordingFixture.CreateAsync(30, publisher: publisher);
        context = fixture.Context;
        var (target, room) = await fixture.AddRoomAsync(100);
        await fixture.StartSupervisorAsync();
        await WaitForMediaAsync(fixture, room);
        room.IsLive = false;

        await RecordingFixture.WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref waitingPublications) >= 2), "waiting state notification retries after a temporary failure", 10);
        await WaitForStateAsync(fixture, room, "Waiting");
        var saved = await fixture.Context.Collection<Streamer>("streamers").Find(x => x.Id == target.Id).SingleAsync();
        Assert.Equal("Waiting", saved.State);
        Assert.Null(saved.Error);
        Assert.Equal(1, room.Connections);
        await fixture.AssertCommittedFilesAsync(true);
    }

    private static Task WaitForMediaAsync(RecordingFixture fixture, ControlledRoom room)
    {
        return RecordingFixture.WaitUntilAsync(async () => room.ActiveStreams == 1 && room.ActiveSubscriptions == 1
            && (await fixture.SegmentsAsync()).Any(x => x.DurationMs > 1000) && (await fixture.SessionsAsync()).Any(value => value.TotalBytes > 0), "open media connection commits data", 10);
    }

    private static Task WaitForStateAsync(RecordingFixture fixture, ControlledRoom room, string state)
    {
        return RecordingFixture.WaitUntilAsync(async () =>
        {
            if (room.ActiveStreams != 0 || room.ActiveSubscriptions != (state == "Waiting" ? 1 : 0))
            {
                return false;
            }
            var sessions = await fixture.SessionsAsync();
            if (sessions.Count != 1 || sessions[0].State != state || (await fixture.SegmentsAsync()).Any(x => !x.IsClosed))
            {
                return false;
            }
            return (await ReadManifestAsync(fixture, sessions[0])).Session.State == state;
        }, "offline broadcast stops media, keeps its lifecycle listener while waiting and updates session state", 10);
    }

    private static async Task<SessionManifest> ReadManifestAsync(RecordingFixture fixture, BroadcastSession session)
    {
        var path = Path.Combine(MediaPaths.Resolve(fixture.StoragePath, session.DirectoryPath), "场次.json");
        return JsonSerializer.Deserialize<SessionManifest>(await File.ReadAllTextAsync(path), JsonFiles.Options)!;
    }
}
