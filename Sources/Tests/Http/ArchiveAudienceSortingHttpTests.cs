using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;

namespace Yohuke.LiveRecorder.Http.Tests;

/// <summary>验证档案观众名单在整份快照上排序，并以指定页长或整份返回。</summary>
public sealed class ArchiveAudienceSortingHttpTests
{
    private const int ROW_COUNT = 103;
    private const int PAGE_SIZE = 30;

    /// <summary>大航海的昵称、等级和陪伴天数支持双向跨页排序，并保留原始榜单顺序。</summary>
    [MongoHttpFact]
    public async Task GuardRosterSortsTheWholeSnapshotBeforePaging()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = await CreateStreamerAsync(fixture);
        var observedAt = DateTime.UtcNow.AddHours(-1);
        var snapshot = new AudienceGuardSnapshot
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, StreamerUid = "90", State = "Published",
            IsActive = false, FinishedAtUtc = observedAt, PublishedAtUtc = observedAt, MemberCount = ROW_COUNT
        };
        await fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION).InsertOneAsync(snapshot);
        var members = Enumerable.Range(0, ROW_COUNT).Select(index => new AudienceGuardMember
        {
            SnapshotId = snapshot.Id, Uid = Uid(index), Rank = index + 1,
            UserName = index switch
            {
                0 or 34 => "Same name",
                7 => "",
                _ => "Fan " + (ROW_COUNT - index).ToString("D2", CultureInfo.InvariantCulture)
            },
            GuardLevel = index == 12 ? null : index % 3 + 1,
            AccompanyDays = index == 17 ? null : 7 * index % ROW_COUNT
        }).ToArray();
        var collection = fixture.Context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION);
        await collection.InsertManyAsync(members.Reverse());
        await collection.InsertOneAsync(new()
        {
            SnapshotId = "another-guard-list", Uid = "1", UserName = "AAAA", AccompanyDays = 9000, GuardLevel = 1
        });
        var path = $"/api/archives/streamers/{streamer.Id}/snapshots/{snapshot.Id}/audience?kind=guards";
        var ranked = members.Select(row => row.Uid);
        await AssertPagesAsync(fixture.Admin, path, ranked);
        foreach (var size in new[] { 10, 25, 30, 50, 100, -1 })
        {
            await AssertPagesAsync(fixture.Admin, path, ranked, size);
        }
        var days = members.Select(row => (row.Uid, row.AccompanyDays));
        await AssertPagesAsync(fixture.Admin, path + "&sortBy=accompanyDays&sortOrder=desc", ByNullableMetric(days, true), -1);
        await AssertPagesAsync(fixture.Admin, path + "&sortBy=accompanyDays&sortOrder=asc", ByNullableMetric(days, false), 10);

        foreach (var descending in new[] { false, true })
        {
            var order = descending ? "desc" : "asc";
            var namedFirst = members.OrderBy(row => string.IsNullOrEmpty(row.UserName));
            var byName = descending
                ? namedFirst.ThenByDescending(row => row.UserName, StringComparer.Ordinal)
                : namedFirst.ThenBy(row => row.UserName, StringComparer.Ordinal);
            await AssertPagesAsync(fixture.Admin, path + "&sortBy=userName&sortOrder=" + order,
                byName.ThenBy(row => NumericUid(row.Uid)).Select(row => row.Uid));
            foreach (var field in new[] { "guardLevel", "accompanyDays" })
            {
                var values = members.Select(row => (row.Uid, field == "guardLevel" ? row.GuardLevel : row.AccompanyDays));
                await AssertPagesAsync(fixture.Admin, path + "&sortBy=" + field + "&sortOrder=" + order,
                    ByNullableMetric(values, descending));
            }
        }

        foreach (var invalid in new[] { "sortBy=medalLevel", "sortBy=unknown", "sortBy=userName&sortOrder=sideways", "sortOrder=desc",
            "pageSize=0", "pageSize=11", "pageSize=-2", "pageSize=-1&page=2", "pageSize=100&page=2147483647", "page=0" })
        {
            using var response = await fixture.Admin.Client.GetAsync(path + "&" + invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var beyond = await fixture.Admin.Client.GetFromJsonAsync<PlatformArchivePage<PlatformArchiveAudience>>(path + "&pageSize=100&page=3");
        Assert.Empty(beyond!.Items);
        Assert.Equal(ROW_COUNT, beyond.Total);
        Assert.Null(beyond.NextPage);
        await collection.DeleteManyAsync(row => row.SnapshotId == snapshot.Id);
        await AssertPagesAsync(fixture.Admin, path, [], -1);
    }

    /// <summary>粉丝牌按真实 UID 数值和归一化后的本主播等级排序，缺失值与零级分别处理。</summary>
    [MongoHttpFact]
    public async Task MedalsSortExactUidsAndResolvedStreamerLevelsAcrossPages()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var streamer = await CreateStreamerAsync(fixture);
        var observedAt = DateTime.UtcNow.AddHours(-1);
        var session = new BroadcastSession
        {
            StreamerId = streamer.Id, RoomId = streamer.RoomId, StartedAtUtc = observedAt.AddMinutes(-10),
            EndedAtUtc = observedAt, DirectoryPath = "medal-audience", HasDanmu = true, State = "Completed",
            MediaState = SessionMediaState.None
        };
        var directory = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕");
        Directory.CreateDirectory(directory);
        var names = Enumerable.Range(0, 40).ToDictionary(Uid, index => index < 2 ? "同名观众" : $"观众{40 - index:D2}");
        var events = new[] { (Uid(0), "曾用名") }.Concat(names.Select(entry => (entry.Key, entry.Value)))
            .Append((Uid(0), "")).Append((Uid(40), ""));
        await File.WriteAllLinesAsync(Path.Combine(directory, "事件.jsonl"), events.Select((entry, index) => JsonSerializer.Serialize(new
        {
            sequence = index + 1, offsetMs = index * 10, kind = "Danmu", userId = entry.Item1, userName = entry.Item2
        })));
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        await fixture.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshSessionAsync(session.Id, default);
        var job = new AudienceMedalJob { Kind = "Session", SessionId = session.Id, State = "Completed", FinishedAtUtc = observedAt, Total = ROW_COUNT };
        await fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION).InsertOneAsync(job);
        var medals = fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        var rows = new List<AudienceMedalSnapshot>();
        var expected = new List<(string Uid, int? Value)>();
        for (var index = 0; index < ROW_COUNT; index++)
        {
            var uid = Uid(index);
            int? level = index switch { 0 => 80, 10 => null, _ => index % 9 };
            AudienceMedalBadge[] badges = [new("91", "其他主播", "其他", 100, true)];
            if (level.HasValue)
            {
                badges = [.. badges, new("90", streamer.Name, "本主播", level.Value, false)];
            }
            var observation = new AudienceMedalSnapshot { Id = job.Id + ":" + uid, Uid = uid, Status = "Complete",
                JobId = index % 2 == 0 ? null : job.Id, ObservedAtUtc = observedAt, Medals = badges };
            if (index is 0 or 10)
            {
                var previous = observation with { Id = "previous-job:" + uid, ObservedAtUtc = observedAt.AddDays(-1) };
                rows.Add(previous);
                observation = observation with { SameStateAsId = previous.Id, Medals = [] };
            }
            rows.Add(observation);
            expected.Add((uid, level));
        }
        rows.Add(new() { Id = job.Id + ":1000000", Uid = "1000000", ObservedAtUtc = DateTime.UtcNow.AddDays(1) });
        await medals.InsertManyAsync(rows.AsEnumerable().Reverse());
        var legacyReferenceId = job.Id + ":" + Uid(10);
        await medals.UpdateOneAsync(row => row.Id == legacyReferenceId, Builders<AudienceMedalSnapshot>.Update
            .Set(row => row.Medals, [new AudienceMedalBadge("90", streamer.Name, "旧值", 99, false)]));
        var path = $"/api/archives/streamers/{streamer.Id}/snapshots/{job.Id}/audience?kind=medals";
        var original = expected.Select(row => row.Uid).Order(StringComparer.Ordinal);
        var roster = await AssertPagesAsync(fixture.Admin, path, original);
        Assert.All(roster, row => Assert.Equal(names.GetValueOrDefault(row.Uid), row.UserName));
        await AssertPagesAsync(fixture.Admin, path, original, -1);
        await AssertPagesAsync(fixture.Admin, path, original, 25);
        await AssertPagesAsync(fixture.Admin, path + "&sortBy=medalLevel&sortOrder=desc", ByNullableMetric(expected, true), -1);
        await AssertPagesAsync(fixture.Admin, path + "&sortBy=medalLevel", ByNullableMetric(expected, false), 50);
        foreach (var descending in new[] { false, true })
        {
            var order = descending ? "desc" : "asc";
            var namedFirst = expected.OrderBy(row => !names.ContainsKey(row.Uid));
            var byName = descending
                ? namedFirst.ThenByDescending(row => names.GetValueOrDefault(row.Uid), StringComparer.Ordinal)
                : namedFirst.ThenBy(row => names.GetValueOrDefault(row.Uid), StringComparer.Ordinal);
            var namedPage = await AssertPagesAsync(fixture.Admin, path + "&sortBy=userName&sortOrder=" + order,
                byName.ThenBy(row => NumericUid(row.Uid)).Select(row => row.Uid));
            Assert.All(namedPage, row => Assert.Equal(names.GetValueOrDefault(row.Uid), row.UserName));
            var byUid = descending ? expected.OrderByDescending(row => NumericUid(row.Uid)) : expected.OrderBy(row => NumericUid(row.Uid));
            await AssertPagesAsync(fixture.Admin, path + "&sortBy=uid" + (descending ? "&sortOrder=desc" : ""), byUid.Select(row => row.Uid));
            var items = await AssertPagesAsync(fixture.Admin, path + "&sortBy=medalLevel&sortOrder=" + order, ByNullableMetric(expected, descending));
            Assert.Equal(80, Assert.Single(items, row => row.Uid == Uid(0)).MedalLevel);
            Assert.Null(Assert.Single(items, row => row.Uid == Uid(10)).MedalLevel);
        }
        using var invalid = await fixture.Admin.Client.GetAsync(path + "&sortBy=accompanyDays");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await fixture.Context.Collection<BroadcastSession>("sessions").UpdateOneAsync(row => row.Id == session.Id,
            Builders<BroadcastSession>.Update.Set(row => row.IsHidden, true));
        var hidden = await AssertPagesAsync(fixture.Admin, path + "&sortBy=userName", expected.OrderBy(row => NumericUid(row.Uid)).Select(row => row.Uid), -1);
        Assert.All(hidden, row => Assert.Null(row.UserName));
    }

    private static IEnumerable<string> ByNullableMetric(IEnumerable<(string Uid, int? Value)> values, bool descending)
    {
        var knownFirst = values.OrderBy(row => !row.Value.HasValue);
        var ordered = descending ? knownFirst.ThenByDescending(row => row.Value) : knownFirst.ThenBy(row => row.Value);
        return ordered.ThenBy(row => NumericUid(row.Uid)).Select(row => row.Uid);
    }

    private static long NumericUid(string uid) => long.Parse(uid, CultureInfo.InvariantCulture);

    private static string Uid(int index) => index switch
    {
        0 => "9007199254740992",
        1 => "9007199254740993",
        2 => "2",
        3 => "10",
        _ => (200 + index).ToString(CultureInfo.InvariantCulture)
    };

    private static async Task<Streamer> CreateStreamerAsync(HttpServerFixture fixture)
    {
        var streamer = new Streamer { Uid = 90, RoomId = 123, Name = "档案主播", IsMonitored = false, Enabled = false };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        return streamer;
    }

    private static async Task<PlatformArchiveAudience[]> AssertPagesAsync(HttpBrowser viewer, string path, IEnumerable<string> expectedIds,
        int? requestedPageSize = null)
    {
        var expected = expectedIds.ToArray();
        var items = new List<PlatformArchiveAudience>();
        var size = requestedPageSize ?? PAGE_SIZE;
        var limit = size == -1 ? Math.Max(1, expected.Length) : size;
        var pages = Math.Max(1, (expected.Length + limit - 1) / limit);
        if (requestedPageSize.HasValue)
        {
            path += "&pageSize=" + size.ToString(CultureInfo.InvariantCulture);
        }
        for (var page = 1; page <= pages; page++)
        {
            var data = await viewer.Client.GetFromJsonAsync<PlatformArchivePage<PlatformArchiveAudience>>(path + "&page=" + page);
            Assert.NotNull(data);
            Assert.Equal(page, data.Page);
            Assert.Equal(size, data.PageSize);
            Assert.Equal(expected.Length, data.Total);
            Assert.Equal(page < pages ? page + 1 : (int?)null, data.NextPage);
            Assert.Equal(expected.Skip((page - 1) * limit).Take(limit), data.Items.Select(row => row.Uid));
            items.AddRange(data.Items);
        }
        return items.ToArray();
    }
}
