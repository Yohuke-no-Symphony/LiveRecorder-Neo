using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Application.Bilibili;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Recording.Contracts;
using Yohuke.LiveRecorder.Server.Contracts;
using Xunit;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证房间配置端点向旧客户端兼容提供录制模式。</summary>
public sealed class RecordingTargetModeHttpTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateUsesIndependentSelectionsAndPreservesLegacyRecorderDefaults(bool defaultLiveData)
    {
        var room = new LiveRoomSnapshot(123, 1, "主播", "", "", "", false, null);
        var omitted = new TargetRequest(room.RoomId).CreateTarget(room, null, defaultLiveData);
        Assert.Equal((true, defaultLiveData), omitted.GetLiveCapture(defaultLiveData));
        Assert.Null(omitted.RecordDanmu);
        Assert.False(omitted.DataCollectionEnabled);
        var legacy = new TargetRequest(room.RoomId, Enabled: false, CaptureMode: RecordingCaptureMode.DataOnly,
            DataCollectionEnabled: true).CreateTarget(room, null, defaultLiveData);
        Assert.Equal((false, false), legacy.GetLiveCapture(defaultLiveData));
        Assert.True(legacy.DataCollectionEnabled);
        var flags = new[] { false, true };
        foreach (var video in flags)
        {
            foreach (var liveData in flags)
            {
                foreach (var platform in flags)
                {
                    var target = new TargetRequest(room.RoomId, VideoEnabled: video, LiveDataEnabled: liveData,
                        DataCollectionEnabled: platform).CreateTarget(room, null, defaultLiveData);
                    Assert.Equal((video, liveData), target.GetLiveCapture(defaultLiveData));
                    Assert.Equal(platform, target.DataCollectionEnabled);
                }
            }
        }
    }

    [MongoHttpFact]
    public async Task IndependentCaptureSwitchesPreservePlatformSelectionAndConcurrentChanges()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        await fixture.App.Services.GetServices<IHostedService>().OfType<RecordingSupervisor>().Single().StopAsync(default);
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        var target = new Streamer { RoomId = 123, Uid = 1, IsMonitored = false, Enabled = false,
            DataCollectionEnabled = true, AccountId = "original", Quality = 80 };
        await streamers.InsertOneAsync(target);
        var endpoint = $"/api/collection/targets/{target.Id}/capture";
        using var denied = await fixture.NewBrowser().SendAsync(HttpMethod.Patch, endpoint, new { videoEnabled = true });
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var flags = new[] { false, true };
        foreach (var platform in flags)
        {
            using var saved = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/archives/streamers/{target.Id}/collection",
                new { enabled = platform });
            saved.EnsureSuccessStatusCode();
            foreach (var video in flags)
            {
                foreach (var liveData in flags)
                {
                    using var response = await fixture.Admin.SendAsync(HttpMethod.Patch, endpoint,
                        new { videoEnabled = video, liveDataEnabled = liveData });
                    response.EnsureSuccessStatusCode();
                    var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
                    Assert.Equal(video, body["videoEnabled"]!.GetValue<bool>());
                    Assert.Equal(liveData, body["liveDataEnabled"]!.GetValue<bool>());
                    Assert.Equal(platform, body["dataCollectionEnabled"]!.GetValue<bool>());
                    Assert.Equal(video || liveData, body["enabled"]!.GetValue<bool>());
                }
            }
        }
        using var pauseVideo = await fixture.Admin.SendAsync(HttpMethod.Patch, endpoint, new { videoEnabled = false });
        pauseVideo.EnsureSuccessStatusCode();
        var results = await Task.WhenAll(fixture.Admin.SendAsync(HttpMethod.Patch, endpoint, new { videoEnabled = true }),
            fixture.Admin.SendAsync(HttpMethod.Patch, endpoint, new { liveDataEnabled = false, accountId = (string?)null }));
        foreach (var result in results)
        {
            result.EnsureSuccessStatusCode();
            result.Dispose();
        }
        var persisted = await streamers.Find(row => row.Id == target.Id).SingleAsync();
        Assert.Equal((true, false), persisted.GetLiveCapture(true));
        Assert.True(persisted.DataCollectionEnabled);
        Assert.Null(persisted.AccountId);
        Assert.Equal(80, persisted.Quality);
    }

    [MongoHttpFact]
    public async Task ModeIsExplicitAndMissingFieldPreservesTheSetting()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        var target = new Streamer { RoomId = 157, Name = "mode target", Enabled = false };
        await streamers.InsertOneAsync(target);
        var endpoint = $"/api/streamers/{target.Id}";

        using var invalid = await fixture.Admin.SendAsync(HttpMethod.Put, endpoint, new { enabled = false, captureMode = 17 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var dataOnly = await fixture.Admin.SendAsync(HttpMethod.Put, endpoint, new { enabled = false, captureMode = "DataOnly" });
        Assert.Equal(HttpStatusCode.OK, dataOnly.StatusCode);
        Assert.Equal(RecordingCaptureMode.DataOnly, (await dataOnly.Content.ReadFromJsonAsync<Streamer>())?.CaptureMode);

        using var omitted = await fixture.Admin.SendAsync(HttpMethod.Put, endpoint, new { enabled = false, quality = 100 });
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        Assert.Equal(RecordingCaptureMode.DataOnly, (await omitted.Content.ReadFromJsonAsync<Streamer>())?.CaptureMode);

        using var video = await fixture.Admin.SendAsync(HttpMethod.Put, endpoint, new { enabled = false, captureMode = "Video" });
        Assert.Equal(HttpStatusCode.OK, video.StatusCode);
        Assert.Equal(RecordingCaptureMode.Video, (await streamers.Find(item => item.Id == target.Id).SingleAsync()).CaptureMode);
    }
}
