using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证运营报表默认配置、个人预设和生成快照的授权与持久化。</summary>
public sealed class OperationsAnalyticsParametersHttpTests
{
    private const string API = "/api/operations-analytics";
    private const string SETTINGS = "/api/settings";

    /// <summary>站点默认只允许管理员写入，报表冻结参数，预设与上次条件始终按账号隔离。</summary>
    [MongoHttpFact]
    public async Task FreezesEffectiveParametersAndKeepsPersonalPresetsPrivate()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var user = await fixture.CreateUserAsync("operations-presets@example.test");
        using (var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{user.Id}/permissions",
                   new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS }))
        {
            grant.EnsureSuccessStatusCode();
        }
        var owner = fixture.NewBrowser();
        await owner.LoginAsync(user.Email, HttpServerFixture.USER_PASSWORD);
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(new() { RoomId = 123, Name = "测试直播间" });

        var defaults = new OperationsAnalyticsDefaults
        {
            RecentDays = 10,
            Parameters = new() { OperatingDayStartMinute = 300, ContinuousGapMinutes = 45 }
        };
        var settings = (await fixture.Admin.Client.GetFromJsonAsync<JsonObject>(SETTINGS))!;
        settings["operationsAnalyticsDefaults"] = JsonSerializer.SerializeToNode(defaults, JsonSerializerOptions.Web);
        using var deniedDefaults = await owner.SendAsync(HttpMethod.Put, SETTINGS, settings);
        Assert.Equal(HttpStatusCode.Forbidden, deniedDefaults.StatusCode);
        using var savedDefaults = await fixture.Admin.SendAsync(HttpMethod.Put, SETTINGS, settings);
        savedDefaults.EnsureSuccessStatusCode();
        var catalog = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsRoomsResponse>(API + "/rooms"))!;
        Assert.Equal(defaults, catalog.Defaults);
        Assert.Equal(9, catalog.DefaultEndDate.DayNumber - catalog.DefaultStartDate.DayNumber);

        var presetRequest = new OperationsAnalyticsPresetRequest("  夜间活动  ", ["123", "0123"], defaults.Parameters);
        using var created = await owner.SendAsync(HttpMethod.Post, API + "/presets", presetRequest);
        created.EnsureSuccessStatusCode();
        var preset = (await created.Content.ReadFromJsonAsync<OperationsAnalyticsPreset>())!;
        Assert.Equal("夜间活动", preset.Name);
        Assert.Equal(new[] { "123" }, preset.RoomIds);
        using var deniedEdit = await fixture.Admin.SendAsync(HttpMethod.Put, API + "/presets/" + preset.Id, presetRequest);
        Assert.Equal(HttpStatusCode.NotFound, deniedEdit.StatusCode);
        var other = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsPresetsResponse>(API + "/presets"))!;
        Assert.Empty(other.Items);
        Assert.Null(other.LastUsed);

        var date = new DateOnly(2026, 11, 30);
        var query = new OperationsAnalyticsQuery { RoomIds = ["123"], StartDate = date, EndDate = date };
        using var submitted = await owner.SendAsync(HttpMethod.Post, API + "/reports", query);
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        var status = (await submitted.Content.ReadFromJsonAsync<OperationsAnalyticsReportStatus>())!;
        Assert.Equal(defaults.Parameters, status.Query?.Parameters);
        var job = await fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION)
            .Find(value => value.Id == status.Id).SingleAsync();
        var range = OperationsAnalyticsCalendar.RangeUtc(status.Query!, TimeZoneInfo.FindSystemTimeZoneById(catalog.TimeZone));
        Assert.Equal(range.FromUtc, job.ReportFromUtc);
        Assert.Equal(range.ToUtc, job.ReportToUtc);

        using var renamed = await owner.SendAsync(HttpMethod.Put, API + "/presets/" + preset.Id, presetRequest with { Name = "复访" });
        renamed.EnsureSuccessStatusCode();
        var own = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsPresetsResponse>(API + "/presets"))!;
        Assert.Equal("复访", Assert.Single(own.Items).Name);
        Assert.Equal(date, own.LastUsed?.StartDate);
        Assert.Equal(date, own.LastUsed?.EndDate);
        Assert.Equal(defaults.Parameters, own.LastUsed?.Parameters);
        using var removed = await owner.SendAsync(HttpMethod.Delete, API + "/presets/" + preset.Id);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var remaining = (await owner.Client.GetFromJsonAsync<OperationsAnalyticsPresetsResponse>(API + "/presets"))!;
        Assert.Empty(remaining.Items);
        Assert.NotNull(remaining.LastUsed);
    }
}
