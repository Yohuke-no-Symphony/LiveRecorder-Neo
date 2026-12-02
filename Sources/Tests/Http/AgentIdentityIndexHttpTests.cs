using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Xunit.Abstractions;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AgentIdentityIndexHttpTests(ITestOutputHelper output)
{
    [MongoHttpFact]
    public async Task IndexesOnlyCommittedAppendsAndRejectsObsoleteScopesAndHiddenSessions()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var session = new BroadcastSession { RoomId = 42, DirectoryPath = "identity-regression", StartedAtUtc = DateTime.UtcNow.AddMinutes(-10) };
        var sessions = fixture.Context.Collection<BroadcastSession>("sessions");
        await sessions.InsertOneAsync(session);
        var indexer = fixture.App.Services.GetRequiredService<AgentIdentityIndexer>();
        var index = fixture.App.Services.GetRequiredService<AgentIdentityIndex>();
        var ct = CancellationToken.None;
        await index.EnsureIndexesAsync(ct);
        var directory = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "事件.jsonl");
        var firstLine = Line(1, "100", "曾用名");
        var pendingLine = Line(2, "100", "新 名字🌙");
        await File.WriteAllTextAsync(path, firstLine + pendingLine.TrimEnd('\n'));
        await indexer.RefreshSessionAsync(session.Id, ct);
        Assert.Empty(await index.SearchAsync("新 名字", "user", ct));
        var initial = await index.Checkpoints.Find(c => c.Id == session.Id).SingleAsync();
        Assert.Equal(Encoding.UTF8.GetByteCount(firstLine), initial.Sources[0].Committed);
        await File.AppendAllTextAsync(path, "\n" + Line(3, "101", "新 名字🌙") + Line(4, "100", ""));
        await indexer.RefreshSessionAsync(session.Id, ct);
        var appended = await index.Checkpoints.Find(c => c.Id == session.Id).SingleAsync();
        Assert.Equal(initial.Generation, appended.Generation);
        Assert.True(appended.Sources[0].Committed > initial.Sources[0].Committed);
        var count = indexer.ArchiveReads;
        File.Move(path, path + ".test-backup");
        try
        {
            var names = await index.SearchAsync("名字🌙", "user", ct);
            Assert.Equal(new[] { "100", "101" }, names.Select(n => n.Id));
            Assert.Equal(new AgentMentionCandidate("user", "100", "新 名字🌙"), (await index.SearchAsync("", "user", ct))[0]);
            Assert.Equal("新 名字🌙", Assert.Single(await index.SearchAsync("100", "user", ct)).Name);
            Assert.Empty(await index.SearchAsync("名字", "room", ct));
            var (sourceIds, streamerUids) = await index.BindAsync([new("user", "100", "曾用名"), new("user", "101", "新 名字🌙")], ct);
            Assert.Equal(session.Id, Assert.Single(sourceIds));
            Assert.Empty(streamerUids);
            Assert.Equal(400, (await Assert.ThrowsAsync<InfrastructureException>(() =>
                index.BindAsync([new("user", "101", "曾用名")], ct))).StatusCode);
            Assert.Equal(count, indexer.ArchiveReads);
        }
        finally
        {
            File.Move(path + ".test-backup", path);
        }
        await File.WriteAllTextAsync(path, Line(1, "102", "替换归档"));
        await indexer.RefreshSessionAsync(session.Id, ct);
        Assert.Empty(await index.SearchAsync("曾用名", "user", ct));
        Assert.Equal("102", Assert.Single(await index.SearchAsync("替换", "user", ct)).Id);
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Inc(s => s.MediaRevision, 1));
        Assert.Empty(await index.SearchAsync("替换", "user", ct));
        await indexer.RefreshSessionAsync(session.Id, ct);
        await sessions.UpdateOneAsync(s => s.Id == session.Id, Builders<BroadcastSession>.Update.Set(s => s.IsHidden, true));
        Assert.Empty(await index.SearchAsync("替换", "user", ct));
        await Assert.ThrowsAsync<InfrastructureException>(() => index.BindAsync([new("user", "102", "替换归档")], ct));
    }

    [MongoHttpFact]
    public async Task PublishedStreamerChangesSupportRoomAndAccountIdsAndHistoricalNames()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var room = new Streamer { RoomId = 12881, Uid = 9_007_199_254_740_993, Name = "主播 甲" };
        var rooms = fixture.Context.Collection<Streamer>("streamers");
        await rooms.InsertOneAsync(room);
        var index = fixture.App.Services.GetRequiredService<AgentIdentityIndex>();
        var changes = fixture.App.Services.GetRequiredService<AgentIdentityChanges>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task WaitForName(string name)
        {
            changes.Notify("streamer", room.Id);
            while (!(await index.SearchAsync(name, "room", timeout.Token)).Any(item => item.Name == name))
            {
                await Task.Delay(25, timeout.Token);
            }
        }
        await WaitForName(room.Name);
        await rooms.UpdateOneAsync(s => s.Id == room.Id, Builders<Streamer>.Update.Set(s => s.Name, "主播 乙"));
        await WaitForName("主播 乙");
        Assert.Equal("主播 乙", Assert.Single(await index.SearchAsync("9007199254740993", "room", timeout.Token)).Name);
        Assert.Equal("主播 乙", Assert.Single(await index.SearchAsync("12881", "room", timeout.Token)).Name);
        Assert.Equal("主播 甲", Assert.Single(await index.SearchAsync("甲", "room", timeout.Token)).Name);
        var unlinked = new Streamer { RoomId = 12882, Name = "未知账号" };
        await rooms.InsertOneAsync(unlinked);
        await fixture.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshRoomAsync(unlinked, timeout.Token);
        var (sourceIds, streamerUids) = await index.BindAsync([new("room", "12881", "主播 甲"), new("room", "12882", unlinked.Name)], timeout.Token);
        Assert.Empty(sourceIds);
        Assert.Equal(KeyValuePair.Create("12881", "9007199254740993"), Assert.Single(streamerUids));
        await rooms.UpdateOneAsync(s => s.Id == room.Id, Builders<Streamer>.Update.Set(s => s.IsMonitored, false));
        Assert.Empty(await index.SearchAsync("甲", "room", timeout.Token));
        await Assert.ThrowsAsync<InfrastructureException>(() => index.BindAsync([new("room", "12881", "主播 乙")], timeout.Token));
    }

    [AgentIdentityScaleFact]
    public async Task MeasuresFirstPageForOneHundredThousandIndexedAudienceIdentities()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var session = new BroadcastSession { DirectoryPath = "identity-scale", StartedAtUtc = DateTime.UtcNow.AddDays(-1) };
        var directory = Path.Combine(fixture.StoragePath, session.DirectoryPath, "弹幕");
        Directory.CreateDirectory(directory);
        await using (var file = new StreamWriter(Path.Combine(directory, "事件.jsonl"), false, new UTF8Encoding(false), 65536))
        {
            for (var i = 0; i < 100_000; i++)
            {
                await file.WriteAsync(Line(i + 1, (2_000_000_000L + i).ToString(CultureInfo.InvariantCulture), $"观众{i:D6}"));
            }
        }
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        var watch = Stopwatch.StartNew();
        var index = fixture.App.Services.GetRequiredService<AgentIdentityIndex>();
        var indexer = fixture.App.Services.GetRequiredService<AgentIdentityIndexer>();
        await index.EnsureIndexesAsync(default);
        await indexer.RefreshSessionAsync(session.Id, default);
        Assert.Equal(100_000, await index.Rows.CountDocumentsAsync(row => row.Kind == "user"));
        output.WriteLine($"Indexed 100000 unique UIDs in {watch.Elapsed.TotalSeconds:F1}s.");
        string[] queries = ["", "观众", "091", "2000099942", "观众099999", "不存在"];
        var cold = new List<double>();
        var hot = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            await fixture.RestartAsync();
            await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
            indexer = fixture.App.Services.GetRequiredService<AgentIdentityIndexer>();
            var initialReads = indexer.ArchiveReads;
            var query = queries[round % queries.Length];
            cold.Add(await MeasureAsync(query));
            foreach (var warmQuery in queries)
            {
                hot.Add(await MeasureAsync(warmQuery));
            }
            Assert.Equal(initialReads, indexer.ArchiveReads);
        }
        output.WriteLine($"First authenticated HTTP page after host restart: n={cold.Count}, P50={Percentile(cold, .5):F2}ms, P95={Percentile(cold, .95):F2}ms.");
        output.WriteLine($"Warm authenticated HTTP page: n={hot.Count}, P50={Percentile(hot, .5):F2}ms, P95={Percentile(hot, .95):F2}ms. Archive reads during requests: 0.");

        async Task<double> MeasureAsync(string term)
        {
            var start = Stopwatch.GetTimestamp();
            var response = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>("/api/agent/mentions?q=" + Uri.EscapeDataString(term));
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var items = response!["items"]!.AsArray();
            if (term == "不存在")
            {
                Assert.Empty(items);
            }
            else
            {
                Assert.InRange(items.Count, 1, 32);
            }
            return elapsed;
        }
    }

    private static double Percentile(List<double> values, double percentile) =>
        values.Order().ElementAt((int)Math.Ceiling(values.Count * percentile) - 1);

    private static string Line(int sequence, string uid, string name) => JsonSerializer.Serialize(new
    {
        sequence, offsetMs = sequence * 5, kind = "Danmu", userId = uid, userName = name, text = "records"
    }, JsonFiles.Options) + "\n";
}
