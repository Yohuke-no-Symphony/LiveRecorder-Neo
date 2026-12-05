using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit;
using Yohuke.DanmuCore.Models.Accounts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class AudienceMedalCollectionHttpTests
{
    private const string ADMIN_API = "/api/settings/audience-medals/jobs";
    private const string WORKER_API = "/api/worker/analytics/medals";

    [Theory]
    [InlineData("Failed", "CollectionFailed")]
    [InlineData("Cancelled", null)]
    public void StopsAtPreparationWhenCollectionNeverStarted(string state, string? error)
    {
        var start = DateTime.UtcNow.AddMinutes(-1);
        var finish = start.AddSeconds(5);
        var stages = AudienceMedalStages.Summarize(new()
        {
            State = state, Error = error, PreparationStartedAtUtc = start, FinishedAtUtc = finish
        });
        Assert.Equal(state, stages[0].State);
        Assert.Equal(error, stages[0].Error);
        Assert.Equal(start, stages[0].StartedAtUtc);
        Assert.Equal(finish, stages[0].FinishedAtUtc);
        Assert.Equal(5000d, stages[0].ElapsedMs);
        Assert.Equal("Skipped", stages[1].State);
        Assert.Null(stages[1].StartedAtUtc);
        Assert.Null(stages[1].FinishedAtUtc);
        Assert.Null(stages[1].Error);
    }

    [MongoHttpFact]
    public async Task SavesShortPositiveMedalIntervals()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var settings = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>("/api/settings");
        settings!.Remove("dataCollection");
        var policy = settings!["audienceMedals"]!.AsObject();
        Assert.Equal(10, policy["requestIntervalSeconds"]!.GetValue<int>());
        Assert.True(policy["collectAfterUpload"]!.GetValue<bool>());
        var legacy = settings.DeepClone();
        var oldPolicy = legacy["audienceMedals"]!.AsObject();
        oldPolicy.Remove("collectAfterUpload");
        oldPolicy["enabled"] = false;
        oldPolicy["scanIntervalMinutes"] = 60;
        using var upgraded = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", legacy);
        upgraded.EnsureSuccessStatusCode();
        var current = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>("/api/settings");
        Assert.True(JsonNode.DeepEquals(policy, current!["audienceMedals"]));
        foreach (var seconds in new[] { 2, 1, 0.1, 0.25, 0.5, 86400 })
        {
            policy["requestIntervalSeconds"] = seconds;
            using var response = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", settings);
            response.EnsureSuccessStatusCode();
            var stored = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>("/api/settings");
            Assert.True(JsonNode.DeepEquals(policy, stored!["audienceMedals"]));
        }
        foreach (var seconds in new[] { -1, 0, 0.09, 86400.1 })
        {
            policy["requestIntervalSeconds"] = seconds;
            using var invalid = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", settings);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
    }

    [MongoHttpFact]
    public async Task ReadsCurrentFullJobAndIndividualHistoricalDetailsIndependentlyOfTheRecentWindow()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var current = ADMIN_API + "/current";
        var empty = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>(current);
        Assert.Null(empty!["job"]);
        var jobs = fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        var time = DateTime.UtcNow.AddDays(-3);
        var active = new AudienceMedalJob
        {
            Kind = "All", State = "Paused", Error = "AccountUnavailable", CreatedAtUtc = time,
            Total = 10, Processed = 2, Succeeded = 1, Hidden = 1, AccountId = "admin-only"
        };
        var finished = new AudienceMedalJob
        {
            Kind = "All", State = "Completed", CreatedAtUtc = time.AddMinutes(1), FinishedAtUtc = time.AddMinutes(2)
        };
        await jobs.InsertManyAsync([active, finished]);
        await jobs.InsertManyAsync(Enumerable.Range(1, 55).Select(index => new AudienceMedalJob
        {
            Kind = index % 2 == 0 ? "Report" : "Scheduled", State = "Completed",
            CreatedAtUtc = time.AddHours(index), FinishedAtUtc = time.AddHours(index)
        }));
        var recent = await fixture.Admin.Client.GetFromJsonAsync<AudienceMedalManagementStatus>(ADMIN_API);
        Assert.DoesNotContain(recent!.Jobs, row => row.Id == active.Id);

        var selected = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>(current);
        Assert.Equal(active.Id, selected!["job"]!["id"]!.GetValue<string>());
        var details = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>(ADMIN_API + "/" + active.Id);
        Assert.True(JsonNode.DeepEquals(selected, details));
        var stages = details!["job"]!["stages"]!.Deserialize<TaskStageSummary[]>(JsonFiles.Options)!;
        Assert.Equal(new[] { "Preparing", "CollectingMedals" }, stages.Select(stage => stage.Id));
        Assert.Equal("Completed", stages[0].State);
        Assert.Null(stages[0].StartedAtUtc);
        Assert.Null(stages[0].FinishedAtUtc);
        Assert.Equal("Waiting", stages[1].State);
        Assert.Equal("AccountUnavailable", stages[1].Substate);
        Assert.Equal(20d, stages[1].Progress);
        Assert.Equal(2d, Assert.Single(stages[1].Metrics, metric => metric.Key == "processedViewers").Value);
        Assert.Null(details["cooldownUntilUtc"]);

        using var cancelled = await fixture.Admin.SendAsync(HttpMethod.Post, ADMIN_API + "/" + active.Id + "/cancel");
        cancelled.EnsureSuccessStatusCode();
        var cancelledJob = await cancelled.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("Cancelled", cancelledJob!["stages"]![1]!["state"]!.GetValue<string>());
        var latest = await fixture.Admin.Client.GetFromJsonAsync<JsonObject>(current);
        Assert.Equal(finished.Id, latest!["job"]!["id"]!.GetValue<string>());
        Assert.Equal("Skipped", latest["job"]!["stages"]![1]!["state"]!.GetValue<string>());
        using var missing = await fixture.Admin.Client.GetAsync(ADMIN_API + "/unknown");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var viewer = await fixture.CreateUserAsync("medal-viewer@example.test");
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(viewer.Email, HttpServerFixture.USER_PASSWORD);
        using var forbidden = await browser.Client.GetAsync(ADMIN_API + "/" + active.Id);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var service = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        var emptyJob = await service.QueueAllAsync(null, default);
        await service.TickAsync(default);
        var (noViewers, _) = await service.ReadJobAsync(emptyJob.Id, default);
        Assert.Equal("Completed", noViewers!.State);
        Assert.NotNull(noViewers.PreparationStartedAtUtc);
        Assert.Equal(noViewers.FinishedAtUtc, noViewers.PreparedAtUtc);
        Assert.Null(noViewers.CollectionStartedAtUtc);
        Assert.Equal("Skipped", AudienceMedalStages.Summarize(noViewers)[1].State);
    }

    [MongoHttpFact]
    public async Task HonorsFixedWorkerAndIssuesOneCredentialPerUidAndKeepsImmutableHistory()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var login = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        await SeedAudienceAsync(fixture, ["42"]);
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(settings =>
        {
            settings.DataCollection = settings.EffectiveDataCollection() with { RequestIntervalSeconds = 10.25 };
            return settings;
        });

        var protector = fixture.App.Services.GetRequiredService<ISecretProtector>();
        var credentials = new BilibiliLoginCredentials { Cookie = "SESSDATA=synthetic;bili_jct=synthetic;DedeUserID=99" };
        var account = new BilibiliAccount { Uid = 99, ProtectedCredentials = protector.Protect(JsonSerializer.Serialize(credentials)) };
        await fixture.Context.Collection<BilibiliAccount>("bilibili_accounts").InsertOneAsync(account);
        var worker = new TranscodeWorker { Kind = "Analytics", SecretHash = TranscodeWorkerService.SecretHash("fixture"),
            Capabilities = new() { AudienceMedalExecutionVersion = 1 } };
        var other = new TranscodeWorker { Kind = "Analytics", SecretHash = TranscodeWorkerService.SecretHash("another"),
            Capabilities = new() { AudienceMedalExecutionVersion = 1 } };
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertManyAsync([worker, other]);
        using var submitted = await fixture.Admin.SendAsync(HttpMethod.Post, ADMIN_API, new { accountId = account.Id, workerId = worker.Id });
        submitted.EnsureSuccessStatusCode();
        var job = (await submitted.Content.ReadFromJsonAsync<AudienceMedalJob>())!;
        Assert.Equal(login["user"]!["id"]!.GetValue<string>(), job.OwnerId);
        var collection = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        Assert.Equal(job.Id, (await collection.QueueAllAsync(account.Id, default, worker.Id)).Id);
        await collection.TickAsync(default);
        Assert.Null(await collection.ClaimAsync(other.Id, other.SecretHash, default));
        var (queued, _) = await collection.ReadJobAsync(job.Id, default);
        Assert.True(queued!.WaitingForWorker);
        Assert.NotNull(queued.PreparationStartedAtUtc);
        Assert.True(queued.PreparedAtUtc >= queued.PreparationStartedAtUtc);
        Assert.Null(queued.CollectionStartedAtUtc);
        using var node = new HttpClient { BaseAddress = fixture.Address };
        node.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "fixture");
        node.DefaultRequestHeaders.Add("X-Worker-Id", worker.Id);
        using var claim = await node.PostAsync(WORKER_API + "/claim", null);
        claim.EnsureSuccessStatusCode();
        var lease = (await claim.Content.ReadFromJsonAsync<AudienceMedalAssignment>())!;
        Assert.Equal("42", lease.Uid);
        Assert.Equal(job.Id, lease.JobId);
        node.DefaultRequestHeaders.Add("X-Medal-Lease-Token", lease.LeaseToken);
        var endpoint = WORKER_API + "/" + job.Id;
        var accountData = await node.GetFromJsonAsync<JsonElement>(endpoint + "/credentials");
        Assert.Equal("99", accountData.GetProperty("accountUid").GetString());
        Assert.Equal(credentials.Cookie, accountData.GetProperty("cookie").GetString());
        Assert.Equal(11, accountData.GetProperty("requestIntervalSeconds").GetInt32());
        var (sampling, ordinaryCooldown) = await collection.ReadJobAsync(job.Id, default);
        Assert.Equal("Running", AudienceMedalStages.Summarize(sampling!)[1].State);
        Assert.True(sampling!.CollectionStartedAtUtc >= sampling.PreparedAtUtc);
        Assert.Null(ordinaryCooldown);
        using var repeated = await node.GetAsync(endpoint + "/credentials");
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        using var invalid = await node.PostAsJsonAsync(endpoint + "/complete", new AudienceMedalWorkerResult("Hidden",
            [new("1", "", "牌", 2, false)]));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var result = new AudienceMedalWorkerResult("Complete", [new("9007199254740993", "其他主播", "其他粉丝牌", 5, true)]);
        using var published = await node.PostAsJsonAsync(endpoint + "/complete", result);
        Assert.Equal(HttpStatusCode.NoContent, published.StatusCode);
        using var retry = await node.PostAsJsonAsync(endpoint + "/complete", result);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        var management = await fixture.Admin.Client.GetFromJsonAsync<AudienceMedalManagementStatus>(ADMIN_API);
        var finished = Assert.Single(management!.Jobs);
        Assert.Equal("Completed", finished.State);
        Assert.Equal(1, finished.Total);
        Assert.Equal(1, finished.Processed);
        Assert.Equal(1, finished.Succeeded);
        Assert.True(management.CooldownUntilUtc > DateTime.UtcNow);
        Assert.Equal(sampling.CollectionStartedAtUtc, finished.CollectionStartedAtUtc);
        Assert.True(finished.FinishedAtUtc >= finished.CollectionStartedAtUtc);
        var snapshots = fixture.Context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        var first = Assert.Single(await snapshots.Find(FilterDefinition<AudienceMedalSnapshot>.Empty).ToListAsync());
        var store = fixture.App.Services.GetRequiredService<AudienceMedalStore>();
        var later = first.ObservedAtUtc.AddMinutes(1);
        await snapshots.InsertManyAsync([first with { Id = "failed", Status = "Failed", Medals = [], ObservedAtUtc = later },
            first with { Id = "private", Status = "Hidden", Medals = [], ObservedAtUtc = later.AddMinutes(1) }]);
        Assert.Equal(first.Id, (await store.LatestAsync(["42"], later, default))["42"].Id);
        Assert.Equal("Hidden", (await store.LatestAsync(["42"], later.AddMinutes(1), default))["42"].Status);

        var nextJob = await collection.QueueAllAsync(account.Id, default, worker.Id);
        await collection.TickAsync(default);
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var (waiting, intervalEnd) = await collection.ReadJobAsync(nextJob.Id, default);
        Assert.Equal(management.CooldownUntilUtc, intervalEnd);
        Assert.Equal("RequestInterval", AudienceMedalStages.Summarize(waiting!)[1].Substate);
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        async Task<AudienceMedalAssignment> ReopenRequestWindowAsync()
        {
            await clock.UpdateOneAsync(row => row.Id == "global",
                Builders<AudienceMedalClock>.Update.Set(row => row.CooldownUntilUtc, DateTime.UnixEpoch)
                    .Set(row => row.RateLimitedUntilUtc, DateTime.UnixEpoch)
                    .Set(row => row.LastRequestAtUtc, DateTime.UnixEpoch));
            var assignment = Assert.IsType<AudienceMedalAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal(nextJob.Id, assignment.JobId);
            await collection.ReadCredentialsAsync(worker.Id, worker.SecretHash, nextJob.Id, assignment.LeaseToken, default);
            return assignment;
        }

        var throttled = await ReopenRequestWindowAsync();
        await collection.CompleteAsync(worker.Id, worker.SecretHash, nextJob.Id, throttled.LeaseToken,
            new("RateLimited", [], RetryAfterSeconds: 3600), default);
        var cooling = await clock.Find(row => row.Id == "global").SingleAsync();
        Assert.Equal(1, cooling.RateLimitedAttempts);
        Assert.True(cooling.CooldownUntilUtc > DateTime.UtcNow.AddMinutes(59));
        var (limited, explicitCooldown) = await collection.ReadJobAsync(nextJob.Id, default);
        Assert.Equal(cooling.CooldownUntilUtc, explicitCooldown);
        var stage = AudienceMedalStages.Summarize(limited!)[1];
        Assert.Equal("Running", stage.State);
        Assert.Null(stage.Substate);
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));

        var expired = await ReopenRequestWindowAsync();
        await collection.CompleteAsync(worker.Id, worker.SecretHash, nextJob.Id, expired.LeaseToken, new("AccountUnavailable", []), default);
        var paused = (await collection.StatusAsync(default)).Jobs.Single(row => row.Id == nextJob.Id);
        Assert.Equal("Paused", paused.State);
        Assert.Equal(0, paused.Processed);
        var accounts = fixture.Context.Collection<BilibiliAccount>("bilibili_accounts");
        Assert.Equal("Expired", (await accounts.Find(row => row.Id == account.Id).SingleAsync()).Status);
        var replacement = new BilibiliAccount { Uid = 98,
            ProtectedCredentials = protector.Protect(JsonSerializer.Serialize(new BilibiliLoginCredentials { Cookie = "SESSDATA=another;bili_jct=test;DedeUserID=98" })) };
        await accounts.InsertOneAsync(replacement);
        Assert.Equal(replacement.Id, (await collection.ResumeAsync(nextJob.Id, replacement.Id, default)).AccountId);
        var resumed = await ReopenRequestWindowAsync();
        await collection.CompleteAsync(worker.Id, worker.SecretHash, nextJob.Id, resumed.LeaseToken, new("Hidden", []), default);
        var (recovered, _) = await collection.ReadJobAsync(nextJob.Id, default);
        Assert.Equal(1, recovered!.Hidden);
        Assert.Equal(limited!.CollectionStartedAtUtc, recovered.CollectionStartedAtUtc);
        Assert.Equal(0, (await clock.Find(row => row.Id == "global").SingleAsync()).RateLimitedAttempts);
    }

    [MongoHttpFact]
    public async Task StreamerPreferencesGateSessionMedalsAndGuardSchedulingIndependentlyOfManualCollection()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var services = fixture.App.Services;
        await services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        await services.GetServices<IHostedService>().OfType<AudienceGuardCollector>().Single().StopAsync(default);
        await services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with
            {
                MedalsEnabled = true, CollectMedalsAfterUpload = true, GuardsEnabled = true, GuardCron = null, GuardRecordingCron = null
            };
            return value;
        });
        var session = await SeedAudienceAsync(fixture, ["43"], pending: true);
        var collection = services.GetRequiredService<PlatformCollectionService>();
        var medals = services.GetRequiredService<AudienceMedalCollectionService>();
        var guards = services.GetRequiredService<AudienceGuardCollectionService>();

        await collection.SetAutomaticAsync(session.StreamerId, "Medals", false, default);
        await collection.SetAutomaticAsync(session.StreamerId, "Guards", false, default);
        await medals.TickAsync(default);
        await guards.TickAsync(default);
        Assert.Empty((await medals.StatusAsync(default)).Jobs);
        Assert.Null(await guards.ReadStreamerStatusAsync(session.StreamerId, default));

        await collection.QueueAsync(session.StreamerId, "Medals", default);
        Assert.Equal(session.Id, Assert.Single((await medals.StatusAsync(default)).Jobs).SessionId);
        await collection.QueueAsync(session.StreamerId, "Guards", default);
        Assert.NotNull(await guards.ReadStreamerStatusAsync(session.StreamerId, default));
    }

    [MongoHttpFact]
    public async Task AutomaticSessionRetryAcknowledgesTheSamePendingMedalItemAcrossParallelLeases()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var services = fixture.App.Services;
        await services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        var session = await SeedAudienceAsync(fixture, ["43"], pending: true);
        var protector = services.GetRequiredService<ISecretProtector>();
        BilibiliAccount Account(long uid) => new()
        {
            Uid = uid,
            ProtectedCredentials = protector.Protect(JsonSerializer.Serialize(
                new BilibiliLoginCredentials { Cookie = $"SESSDATA=test;bili_jct=test;DedeUserID={uid}" }))
        };
        var worker = new TranscodeWorker
        {
            Kind = "Analytics", SecretHash = TranscodeWorkerService.SecretHash("parallel-medals"),
            Capabilities = new()
            {
                AudienceMedalExecutionVersion = AudienceMedalAssignment.EXECUTION_VERSION,
                ParallelPlatformCollectionVersion = PlatformCollectionAssignment.PARALLEL_EXECUTION_VERSION
            }
        };
        var accounts = fixture.Context.Collection<BilibiliAccount>("bilibili_accounts");
        var expired = Account(99);
        var replacement = Account(105);
        await accounts.InsertOneAsync(expired);
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        var collection = services.GetRequiredService<AudienceMedalCollectionService>();
        await collection.TickAsync(default);
        Assert.Equal(expired.Id, Assert.Single((await collection.StatusAsync(default)).Jobs).AccountId);
        await accounts.UpdateOneAsync(row => row.Id == expired.Id, Builders<BilibiliAccount>.Update.Set(row => row.Status, "Expired"));
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("Paused", Assert.Single((await collection.StatusAsync(default)).Jobs).State);

        await accounts.InsertOneAsync(replacement);
        await services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with
            {
                MedalsEnabled = true, CollectMedalsAfterUpload = true, ParallelCollectionEnabled = true,
                CollectionAccountIds = [replacement.Id], RateLimitRetryMinutes = 3
            };
            return value;
        });
        await collection.TickAsync(default);
        var first = Assert.IsType<AudienceMedalAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("session-" + session.Id, first.JobId);
        Assert.True(first.RequiresRequestPermit);
        var credentials = await collection.ReadCredentialsAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, default);
        Assert.Equal("105", credentials.AccountUid);
        var limited = new AudienceMedalWorkerResult("RateLimited", [], RetryAfterSeconds: 30);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, limited, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, limited, default);
        Assert.Null(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        var cooling = await clock.Find(row => row.Id == "global").SingleAsync();
        Assert.Equal(1, cooling.RateLimitedAttempts);
        Assert.True(cooling.RateLimitedUntilUtc > DateTime.UtcNow.AddMinutes(2));
        var waiting = Assert.Single((await collection.StatusAsync(default)).Jobs);
        Assert.Equal(0, waiting.Processed);

        await clock.UpdateOneAsync(row => row.Id == "global", Builders<AudienceMedalClock>.Update
            .Set(row => row.CooldownUntilUtc, DateTime.UnixEpoch).Set(row => row.RateLimitedUntilUtc, DateTime.UnixEpoch));
        var retried = Assert.IsType<AudienceMedalAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal(first.JobId, retried.JobId);
        Assert.Equal(first.Uid, retried.Uid);
        await collection.ReadCredentialsAsync(worker.Id, worker.SecretHash, retried.JobId, retried.LeaseToken, default);
        var hidden = new AudienceMedalWorkerResult("Hidden", []);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, retried.JobId, retried.LeaseToken, hidden, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, retried.JobId, retried.LeaseToken, hidden, default);
        var completed = Assert.Single((await collection.StatusAsync(default)).Jobs);
        Assert.Equal("Completed", completed.State);
        Assert.Equal(1, completed.Processed);
        Assert.Equal(1, completed.Hidden);
    }

    [MongoHttpFact]
    public async Task SessionQueueSamplesFreshUsersAndResumesRemainingUidsAfterRestart()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.App.Services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        var session = await SeedAudienceAsync(fixture, ["43", "43", "44"], pending: true);
        await SeedAudienceAsync(fixture, ["42"], directoryName: "older-session");
        var context = fixture.Context;
        var now = DateTime.UtcNow;
        var snapshots = context.Collection<AudienceMedalSnapshot>(AudienceMedalSnapshot.COLLECTION);
        await snapshots.InsertManyAsync([new() { Id = "fresh", Uid = "43", Status = "Complete", ObservedAtUtc = now },
            new() { Id = "stale", Uid = "44", Status = "Complete", ObservedAtUtc = now.AddDays(-8) }]);
        var account = new BilibiliAccount { Uid = 99, ProtectedCredentials = fixture.App.Services.GetRequiredService<ISecretProtector>()
            .Protect(JsonSerializer.Serialize(new BilibiliLoginCredentials { Cookie = "SESSDATA=test;bili_jct=test;DedeUserID=99" })) };
        var accounts = context.Collection<BilibiliAccount>("bilibili_accounts");
        await accounts.InsertOneAsync(account);
        var worker = new TranscodeWorker { Kind = "Analytics", SecretHash = "first", Capabilities = new() { AudienceMedalExecutionVersion = 1 } };
        var other = new TranscodeWorker { Kind = "Analytics", SecretHash = "second",
            Capabilities = new() { AudienceMedalExecutionVersion = AudienceMedalAssignment.EXECUTION_VERSION } };
        await context.Collection<TranscodeWorker>("transcodeWorkers").InsertManyAsync([worker, other]);
        var settings = fixture.App.Services.GetRequiredService<ISettingsStore>();
        await settings.UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { AccountId = account.Id };
            return value;
        });
        var collection = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        await collection.TickAsync(default);
        var job = Assert.Single((await collection.StatusAsync(default)).Jobs);
        Assert.Equal("Session", job.Kind);
        Assert.Equal(session.Id, job.SessionId);
        var sessions = context.Collection<BroadcastSession>("sessions");
        Assert.Null((await sessions.Find(row => row.Id == session.Id).SingleAsync()).PendingMedalCollectionAtUtc);
        await sessions.UpdateOneAsync(row => row.Id == session.Id, Builders<BroadcastSession>.Update.Set(row => row.PendingMedalCollectionAtUtc, now));
        await collection.TickAsync(default);
        Assert.Equal(job.Id, Assert.Single((await collection.StatusAsync(default)).Jobs).Id);
        Assert.Equal(2, job.Total);
        var first = Assert.IsType<AudienceMedalAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("43", first.Uid);
        await collection.ReadCredentialsAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, default);
        await collection.CompleteAsync(worker.Id, worker.SecretHash, first.JobId, first.LeaseToken, new("Complete", []), default);
        Assert.Null(await collection.ClaimAsync(other.Id, other.SecretHash, default));
        await accounts.DeleteOneAsync(row => row.Id == account.Id);
        await fixture.RestartAsync();
        collection = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        var persisted = Assert.Single((await collection.StatusAsync(default)).Jobs);
        Assert.Equal(job.Id, persisted.Id);
        Assert.Equal(1, persisted.Processed);
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        await fixture.Context.Collection<BilibiliAccount>("bilibili_accounts").InsertOneAsync(account);
        await clock.UpdateOneAsync(row => row.Id == "global", Builders<AudienceMedalClock>.Update
            .Set(row => row.CooldownUntilUtc, DateTime.UnixEpoch).Set(row => row.LastRequestAtUtc, DateTime.UnixEpoch));
        var interrupted = Assert.IsType<AudienceMedalAssignment>(await collection.ClaimAsync(worker.Id, worker.SecretHash, default));
        Assert.Equal("44", interrupted.Uid);
        Assert.Null(await collection.ClaimAsync(other.Id, other.SecretHash, default));
        await clock.UpdateOneAsync(row => row.Id == "global",
            Builders<AudienceMedalClock>.Update.Set(row => row.LeaseUntilUtc, DateTime.UnixEpoch));
        var resumed = Assert.IsType<AudienceMedalAssignment>(await collection.ClaimAsync(other.Id, other.SecretHash, default));
        Assert.Equal(interrupted.Uid, resumed.Uid);
        await Assert.ThrowsAsync<InfrastructureException>(() =>
            collection.ReadCredentialsAsync(worker.Id, worker.SecretHash, job.Id, interrupted.LeaseToken, default));
        await fixture.App.Services.GetRequiredService<ISettingsStore>().UpdateAsync(value =>
        {
            value.DataCollection = value.EffectiveDataCollection() with { RequestIntervalSeconds = 0.25 };
            return value;
        });
        var credentials = await collection.ReadCredentialsAsync(other.Id, other.SecretHash, job.Id, resumed.LeaseToken, default);
        Assert.Equal(0.25, credentials.RequestIntervalSeconds);
        var requestWindow = await clock.Find(row => row.Id == "global").SingleAsync();
        Assert.Equal(TimeSpan.FromMilliseconds(250), requestWindow.CooldownUntilUtc - requestWindow.LastRequestAtUtc);
        var invalid = new AudienceMedalWorkerResult("Failed", [], "InvalidResponse");
        await collection.CompleteAsync(other.Id, other.SecretHash, job.Id, resumed.LeaseToken, invalid, default);
        await collection.CompleteAsync(other.Id, other.SecretHash, job.Id, resumed.LeaseToken, invalid, default);
        var completed = Assert.Single((await collection.StatusAsync(default)).Jobs);
        Assert.Equal(2, completed.Processed);
        Assert.Equal(1, completed.Failed);
        Assert.Equal(1, completed.FailureReasons["InvalidResponse"]);
    }

    [MongoHttpFact]
    public async Task KeepsSeparateSessionScopesAndRetriesPreparationUntilTheProjectionIsReady()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.App.Services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        var sessions = fixture.Context.Collection<BroadcastSession>("sessions");
        var first = await SeedAudienceAsync(fixture, ["10", "11"], pending: true, additionalUids: ["11", "14"]);
        var second = await SeedAudienceAsync(fixture, ["11", "12"], directoryName: "second", pending: true);
        var empty = await SeedAudienceAsync(fixture, [], directoryName: "empty", pending: true);
        await SeedAudienceAsync(fixture, ["13"], directoryName: "old");
        await sessions.UpdateOneAsync(row => row.Id == first.Id, Builders<BroadcastSession>.Update.Set(row => row.ProjectionReady, false));
        var service = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        await service.TickAsync(default);
        var jobs = (await service.StatusAsync(default)).Jobs;
        Assert.Equal(3, jobs.Count);
        Assert.Equal("Preparing", jobs.Single(job => job.SessionId == first.Id).State);
        Assert.Equal("Completed", jobs.Single(job => job.SessionId == empty.Id).State);
        await sessions.UpdateOneAsync(row => row.Id == first.Id, Builders<BroadcastSession>.Update.Set(row => row.ProjectionReady, true));
        await service.TickAsync(default);
        var items = fixture.Context.Collection<AudienceMedalWorkItem>("audience_medal_work");
        async Task<string[]> UsersAsync(string sessionId)
        {
            var job = jobs.Single(job => job.SessionId == sessionId);
            return (await items.Find(row => row.JobId == job.Id).SortBy(row => row.Uid).Project(row => row.Uid).ToListAsync()).ToArray();
        }
        Assert.Equal(["10", "11", "14"], await UsersAsync(first.Id));
        Assert.Equal(["11", "12"], await UsersAsync(second.Id));
    }

    [MongoHttpFact]
    public async Task ThreeSessionsQueryTheReturningViewerThreeTimesAndPublishOnlyTwoTimelinePoints()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.App.Services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        var service = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        var store = fixture.App.Services.GetRequiredService<AudienceMedalStore>();
        var history = fixture.App.Services.GetRequiredService<AudienceMedalHistoryService>();
        var account = new BilibiliAccount
        {
            Uid = 99, ProtectedCredentials = fixture.App.Services.GetRequiredService<ISecretProtector>().Protect(
                JsonSerializer.Serialize(new BilibiliLoginCredentials { Cookie = "SESSDATA=test;bili_jct=test;DedeUserID=99" }))
        };
        await fixture.Context.Collection<BilibiliAccount>("bilibili_accounts").InsertOneAsync(account);
        var worker = new TranscodeWorker { Kind = "Analytics", SecretHash = "test", Capabilities = new() { AudienceMedalExecutionVersion = 1 } };
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        var clock = fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock");
        var observations = new List<string>();
        foreach (var level in new[] { 1, 1, 2 })
        {
            var session = await SeedAudienceAsync(fixture, ["42", "42"], directoryName: "upload-" + observations.Count, pending: true);
            await service.TickAsync(default);
            var lease = Assert.IsType<AudienceMedalAssignment>(await service.ClaimAsync(worker.Id, worker.SecretHash, default));
            Assert.Equal("42", lease.Uid);
            await service.ReadCredentialsAsync(worker.Id, worker.SecretHash, lease.JobId, lease.LeaseToken, default);
            await service.CompleteAsync(worker.Id, worker.SecretHash, lease.JobId, lease.LeaseToken,
                new("Complete", [new("100", "主播", "粉丝牌", level, true)]), default);
            var (job, _) = await service.ReadJobAsync(lease.JobId, default);
            Assert.Equal(session.Id, job!.SessionId);
            Assert.Equal("Completed", job.State);
            Assert.Equal(1, job.Succeeded);
            observations.Add(lease.JobId + ":" + lease.Uid);
            await clock.UpdateOneAsync(row => row.Id == "global", Builders<AudienceMedalClock>.Update
                .Set(row => row.CooldownUntilUtc, DateTime.UnixEpoch).Set(row => row.LastRequestAtUtc, DateTime.UnixEpoch));
        }
        var timeline = await history.ReadTimelineAsync("42", DateTime.UtcNow, default);
        Assert.Equal(new[] { observations[0], observations[2] }, timeline.Select(row => row.Id));
        var confirmed = await store.AttemptAsync(observations[1], default);
        Assert.Equal(observations[0], confirmed!.SameStateAsId);
        var upgraded = await store.AttemptAsync(observations[2], default);
        var change = Assert.Single(upgraded!.Changes);
        Assert.Equal("LevelChanged", change.Kind);
        Assert.Equal(2, change.Level);
    }

    [MongoHttpFact]
    public async Task RetiresOldSchedulesAfterTheIssuedRequestAndKeepsManualWork()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        await fixture.App.Services.GetServices<IHostedService>().OfType<AudienceMedalCollector>().Single().StopAsync(default);
        await SeedAudienceAsync(fixture, ["42"]);
        var jobs = fixture.Context.Collection<AudienceMedalJob>(AudienceMedalJob.COLLECTION);
        var running = new AudienceMedalJob { Kind = "Scheduled", State = "Running", Total = 2 };
        var queued = new AudienceMedalJob { Kind = "Scheduled", State = "Queued", Total = 1 };
        var manual = new AudienceMedalJob { Kind = "All", State = "Queued", Total = 2 };
        await jobs.InsertManyAsync([running, queued, manual]);
        var worker = new TranscodeWorker { Kind = "Analytics", SecretHash = "worker", Capabilities = new() { AudienceMedalExecutionVersion = 1 } };
        await fixture.Context.Collection<TranscodeWorker>("transcodeWorkers").InsertOneAsync(worker);
        const string TOKEN = "issued-lease";
        await fixture.Context.Collection<AudienceMedalClock>("audience_medal_clock").InsertOneAsync(new()
        {
            JobId = running.Id, Uid = "42", WorkerId = worker.Id, WorkerCredentialHash = worker.SecretHash,
            AccountVersion = "issued", LeaseTokenHash = TranscodeWorkerService.SecretHash(TOKEN), LeaseUntilUtc = DateTime.UtcNow.AddMinutes(2)
        });
        await fixture.Context.Collection<AudienceMedalWorkItem>("audience_medal_work").InsertOneAsync(new()
        {
            Id = running.Id + ":42", JobId = running.Id, Uid = "42"
        });
        var service = fixture.App.Services.GetRequiredService<AudienceMedalCollectionService>();
        await service.TickAsync(default);
        Assert.Equal("Cancelled", (await jobs.Find(row => row.Id == queued.Id).SingleAsync()).State);
        Assert.Equal("Running", (await jobs.Find(row => row.Id == running.Id).SingleAsync()).State);
        await service.CompleteAsync(worker.Id, worker.SecretHash, running.Id, TOKEN, new("Complete", []), default);
        await service.TickAsync(default);
        var retired = await jobs.Find(row => row.Id == running.Id).SingleAsync();
        Assert.Equal("Cancelled", retired.State);
        Assert.Equal(1, retired.Processed);
        Assert.Equal("Queued", (await jobs.Find(row => row.Id == manual.Id).SingleAsync()).State);
    }

    private static async Task<BroadcastSession> SeedAudienceAsync(HttpServerFixture fixture, string[] uids,
        string directoryName = "medal-queue", bool pending = false, string[]? additionalUids = null)
    {
        var now = DateTime.UtcNow.AddMinutes(-5);
        var streamers = fixture.Context.Collection<Streamer>("streamers");
        var streamer = await streamers.Find(row => row.RoomId == 42).FirstOrDefaultAsync();
        if (streamer is null)
        {
            streamer = new Streamer { RoomId = 42, Uid = 7, DataCollectionEnabled = true };
            await streamers.InsertOneAsync(streamer);
        }
        var session = new BroadcastSession
        {
            StartedAtUtc = now, EndedAtUtc = now.AddMinutes(1), LastMediaAtUtc = now.AddMinutes(1), DirectoryPath = directoryName,
            StreamerId = streamer.Id, RoomId = streamer.RoomId, State = "Completed", HasDanmu = true,
            PendingMedalCollectionAtUtc = pending ? DateTime.UtcNow : null
        };
        await WriteArchiveAsync(directoryName, uids);
        if (additionalUids is not null)
        {
            var extra = directoryName + "-handoff";
            await WriteArchiveAsync(extra, additionalUids);
            session.EventSources = [new() { DirectoryPath = directoryName }, new() { DirectoryPath = extra, StartOffsetMs = 20000 }];
        }
        await fixture.Context.Collection<RecordingSegment>("segments").InsertOneAsync(new()
        {
            SessionId = session.Id, DurationMs = 60000, IsClosed = true, RelativePath = "录像/segment.flv"
        });
        await fixture.Context.Collection<BroadcastSession>("sessions").InsertOneAsync(session);
        if (!pending)
        {
            await fixture.App.Services.GetRequiredService<AgentIdentityIndexer>().RefreshSessionAsync(session.Id, default);
        }
        return session;

        async Task WriteArchiveAsync(string source, string[] users)
        {
            var directory = Path.Combine(fixture.StoragePath, source, "弹幕");
            Directory.CreateDirectory(directory);
            await File.WriteAllLinesAsync(Path.Combine(directory, "事件.jsonl"), users.Select((uid, index) =>
                JsonSerializer.Serialize(new RecordedEventEnvelope
                {
                    EventId = uid, Sequence = index + 1, Kind = "Danmu", UserId = uid, OffsetMs = index, ReceivedAtUtc = now.AddMilliseconds(index)
                }, JsonFiles.Options)));
        }
    }
}
