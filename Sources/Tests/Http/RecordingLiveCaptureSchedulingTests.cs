using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Recording.Contracts;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证远端录像的独立开关、能力门禁与持久房间归属兼容。</summary>
public sealed class RecordingLiveCaptureSchedulingTests
{
    [MongoHttpFact]
    public async Task UpdatesBothCaptureControlsWithoutReplacingOwnershipAndStopsWhenBothAreOff()
    {
        await using var fixture = await PrepareAsync();
        var worker = await WorkerAsync(fixture, RecordingAssignment.LIVE_CAPTURE_SWITCH_VERSION);
        var target = new Streamer { RoomId = 810301, Uid = 7, RecordDanmu = true };
        var targets = fixture.Context.Collection<Streamer>("streamers");
        await targets.InsertOneAsync(target);
        var ownership = fixture.App.Services.GetRequiredService<RecordingOwnershipService>();
        var reservation = (await ownership.TryAcquireWorkerAsync(target, worker.Id, default))!;
        var scheduler = fixture.App.Services.GetRequiredService<RecordingJobScheduler>();
        Task<RecordingAssignment> ReadAsync() => scheduler.GetAssignmentAsync(worker.Id, reservation.Id,
            reservation.Generation, ownership.Token(reservation), default);
        var first = await ReadAsync();
        Assert.True(first.Enabled);
        Assert.False(first.EndBroadcastOnStop);
        Assert.True(first.RecordDanmu);
        await using (await ownership.LockTargetAsync(target.RoomId, default))
        {
            await ownership.RequireLiveCaptureChangeUnderLockAsync(target, true, false, true, default);
            target.RecordDanmu = false;
            await targets.ReplaceOneAsync(row => row.Id == target.Id, target);
        }
        var videoOnly = await ReadAsync();
        Assert.False(videoOnly.RecordDanmu);
        Assert.Equal(RecordingCaptureMode.Video, videoOnly.CaptureMode);
        Assert.True(videoOnly.ConfigurationRevision > first.ConfigurationRevision);
        await using (await ownership.LockTargetAsync(target.RoomId, default))
        {
            await ownership.RequireLiveCaptureChangeUnderLockAsync(target, false, true, true, default);
            target.CaptureMode = RecordingCaptureMode.DataOnly;
            await targets.ReplaceOneAsync(row => row.Id == target.Id, target);
        }
        var dataOnly = await ReadAsync();
        Assert.True(dataOnly.RecordDanmu);
        Assert.Equal(RecordingCaptureMode.DataOnly, dataOnly.CaptureMode);
        Assert.Equal(first.AssignmentId, dataOnly.AssignmentId);
        Assert.Equal(first.Generation, dataOnly.Generation);
        Assert.Equal(first.Token, dataOnly.Token);
        await using (await ownership.LockTargetAsync(target.RoomId, default))
        {
            await ownership.RequireLiveCaptureChangeUnderLockAsync(target, false, false, true, default);
            target.Enabled = false;
            await targets.ReplaceOneAsync(row => row.Id == target.Id, target);
        }
        var disabled = await ReadAsync();
        Assert.False(disabled.Enabled);
        Assert.True(disabled.EndBroadcastOnStop);
        var persisted = await fixture.Context.Collection<RecordingAssignmentRecord>("recordingAssignments")
            .Find(row => row.Id == reservation.Id).SingleAsync();
        Assert.Equal("StopRequested", persisted.State);
        Assert.Equal(reservation.Id, (await ownership.GetAsync(target.RoomId))!.AssignmentId);
    }

    [MongoHttpFact]
    public async Task OldWorkersCannotChangeLiveCaptureButCanAlwaysDrainAStoppedRoom()
    {
        await using var fixture = await PrepareAsync();
        var ownership = fixture.App.Services.GetRequiredService<RecordingOwnershipService>();
        foreach (var version in new[] { 2, RecordingAssignment.DATA_ONLY_WORKER_VERSION })
        {
            var worker = await WorkerAsync(fixture, version);
            var target = new Streamer { RoomId = 810400 + version, Uid = 7, RecordDanmu = true };
            await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(target);
            Assert.NotNull(await ownership.TryAcquireWorkerAsync(target, worker.Id, default));
            await using var roomLock = await ownership.LockTargetAsync(target.RoomId, default);
            var unsupported = await Assert.ThrowsAsync<InfrastructureException>(() =>
                ownership.RequireLiveCaptureChangeUnderLockAsync(target, false, true, true, default));
            Assert.Equal(409, unsupported.StatusCode);
            await ownership.RequireLiveCaptureChangeUnderLockAsync(target, true, true, true, default);
            await ownership.RequireLiveCaptureChangeUnderLockAsync(target, false, false, true, default);
        }
    }

    [MongoHttpFact]
    public async Task IndependentLogicalBroadcastCannotBeHandedToAnOlderWorker()
    {
        await using var fixture = await PrepareAsync();
        var old = await WorkerAsync(fixture, RecordingAssignment.DATA_ONLY_WORKER_VERSION);
        var current = await WorkerAsync(fixture, RecordingAssignment.LIVE_CAPTURE_SWITCH_VERSION);
        var target = new Streamer { RoomId = 810501, Uid = 7 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(target);
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(new()
        {
            StreamerId = target.Id, RoomId = target.RoomId, StartedAtUtc = DateTime.UtcNow,
            Lifecycle = new() { SupportsIndependentCapture = true, MediaTimeoutEnabled = false }
        });
        var ownership = fixture.App.Services.GetRequiredService<RecordingOwnershipService>();
        Assert.Null(await ownership.TryAcquireWorkerAsync(target, old.Id, default));
        Assert.NotNull(await ownership.TryAcquireWorkerAsync(target, current.Id, default));
    }

    private static async Task<HttpServerFixture> PrepareAsync()
    {
        var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.App.Services.GetServices<IHostedService>().OfType<RecordingSupervisor>().Single().StopAsync(default);
        return fixture;
    }

    private static async Task<TranscodeWorker> WorkerAsync(HttpServerFixture fixture, int version)
    {
        var worker = (await fixture.App.Services.GetRequiredService<TranscodeWorkerService>()
            .CreateAsync("capture-switch-" + version, "Recording", default)).Worker;
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").UpdateOneAsync(row => row.Id == worker.Id,
            Builders<TranscodeWorker>.Update.Set(row => row.Capabilities.RecordingVersion, version));
        return worker;
    }
}
