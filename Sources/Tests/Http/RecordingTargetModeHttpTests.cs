using System.Net;
using System.Net.Http.Json;
using MongoDB.Driver;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Recording.Contracts;
using Xunit;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证房间配置端点向旧客户端兼容提供录制模式。</summary>
public sealed class RecordingTargetModeHttpTests
{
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
