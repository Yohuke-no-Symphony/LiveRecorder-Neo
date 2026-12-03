using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.Http.Tests;

public sealed class OperationsGuardAnalyticsTests
{
    private static readonly DateTime End = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CountsEachViewerInOneGroupAndKeepsStaleOrUnknownTiersSeparate()
    {
        var snapshot = new OperationsGuardSnapshotReference("123", "id", End);
        var observed = new OperationsGuardRoomAccumulator("123", snapshot, "Observed");
        observed.Add(3, new() { PayingUsers = 1, GuardCount = 2, GuardAmount = 65 });
        observed.Add(3, new());
        observed.Add(1, new() { PayingUsers = 1, GuardCount = 1, GuardAmount = 100 });
        observed.Add(null, new() { GuardCount = 1 });

        var current = observed.Build();
        Assert.Equal(3, current.CoveredUsers);
        Assert.Equal(new OperationsGuardGroup(3, 2, 1, 0.5m, 2, 65), Assert.Single(current.Groups, group => group.GuardLevel == 3));
        Assert.Null(Assert.Single(current.Groups, group => group.GuardLevel == 2).PayingRate);
        Assert.Equal(new OperationsGuardGroup(null, 1, 0, 0, 1, 0), Assert.Single(current.Groups, group => group.GuardLevel is null));
        Assert.Equal(165, current.Groups.Sum(group => group.GuardAmount));

        var stale = new OperationsGuardRoomAccumulator("123", snapshot, "Stale");
        stale.Add(3, new() { PayingUsers = 1, GuardCount = 2, GuardAmount = 65 });
        Assert.Equal(0, stale.Build().CoveredUsers);
        Assert.Equal(new OperationsGuardGroup(null, 1, 1, 1, 2, 65), Assert.Single(stale.Build().Groups, group => group.GuardLevel is null));
    }

    [MongoHttpFact]
    public async Task PinsOnlyPublishedSnapshotsBeforeTheExclusiveEndAndSharesThemWithUidLookup()
    {
        await using var fixture = await HttpServerFixture.CreateAsync();
        await fixture.InstallAsync();
        var owner = await fixture.Admin.LoginAsync(HttpServerFixture.ADMIN_EMAIL, HttpServerFixture.ADMIN_PASSWORD);
        var created = End.AddHours(1);
        var snapshots = fixture.Context.Collection<AudienceGuardSnapshot>(AudienceGuardSnapshot.COLLECTION);
        var historical = Snapshot(End.AddHours(-2), End.AddHours(-2), "Published");
        await snapshots.InsertManyAsync([
            historical,
            Snapshot(End, End, "Published"),
            Snapshot(End.AddHours(-1), created.AddSeconds(1), "Published"),
            Snapshot(End.AddMinutes(-1), End.AddMinutes(-1), "Failed"),
            Snapshot(End.AddMinutes(-1), End.AddMinutes(-1), "Published", "101")
        ]);
        var job = new OperationsAnalyticsJob
        {
            OwnerId = owner["user"]!["id"]!.GetValue<string>(), Kind = OperationsAnalyticsAssignment.BUILD_REPORT,
            State = "Completed", CreatedAtUtc = created, Fingerprint = "guards-v1", ReportToUtc = End,
            ReportQuery = new() { StartDate = new(2026, 9, 1), EndDate = new(2026, 9, 30), RoomIds = ["123"] },
            ReportRooms = [new() { Id = "123", StreamerId = "100" }], ReportTimeZone = "UTC"
        };
        var service = fixture.App.Services.GetRequiredService<OperationsGuardAnalyticsService>();
        job.GuardSnapshots = await service.FreezeAsync(job.ReportRooms, created, End, CancellationToken.None);
        Assert.Equal(historical.Id, Assert.Single(job.GuardSnapshots).SnapshotId);

        await OperationsAnalyticsHistoryHttpTests.WriteSnapshotAsync(fixture, job);
        await fixture.Context.Collection<OperationsAnalyticsJob>(OperationsAnalyticsJob.COLLECTION).InsertOneAsync(job);
        var members = fixture.Context.Collection<AudienceGuardMember>(AudienceGuardMember.COLLECTION);
        await members.InsertManyAsync([
            new() { SnapshotId = historical.Id, Uid = "42", GuardLevel = 3, AccompanyDays = 0 },
            new() { SnapshotId = historical.Id, Uid = "9007199254740993", GuardLevel = 1, AccompanyDays = 25 }
        ]);
        var report = new OperationsAnalyticsReport { Query = job.ReportQuery, ToUtc = End };
        var largeUid = await service.ReadMembershipsAsync(job, report, new() { Uid = "9007199254740993" }, CancellationToken.None);
        Assert.Equal(new OperationsGuardMembership("123", historical.Id, historical.FinishedAtUtc, 1, 25, "Observed", 0, 0),
            Assert.Single(largeUid.GuardMemberships));
        var absent = await service.ReadMembershipsAsync(job, report, new() { Uid = "9007199254740992" }, CancellationToken.None);
        Assert.Equal(new OperationsGuardMembership("123", historical.Id, historical.FinishedAtUtc, null, null, "NotListed", 0, 0),
            Assert.Single(absent.GuardMemberships));

        var reportPath = $"/api/operations-analytics/reports/{job.Id}";
        var groupsPath = reportPath + "/guards?snapshot=true";
        var groups = (await fixture.Admin.Client.GetFromJsonAsync<OperationsGuardPage>(groupsPath))!;
        Assert.Equal(End, groups.AsOfUtc);
        var room = Assert.Single(groups.Items);
        Assert.Equal(historical.Id, room.SnapshotId);
        Assert.Equal(1, room.CoveredUsers);
        Assert.Equal(new OperationsGuardGroup(3, 1, 1, 1, 0, 0), Assert.Single(room.Groups, group => group.GuardLevel == 3));

        var lookupPath = reportPath + "/users/lookup?snapshot=true";
        using var response = await fixture.Admin.SendAsync(HttpMethod.Post, lookupPath, new { uid = "42" });
        response.EnsureSuccessStatusCode();
        var user = (await response.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>())!;
        Assert.Equal(new OperationsGuardMembership("123", historical.Id, historical.FinishedAtUtc, 3, 0, "Observed", 0, 0),
            Assert.Single(user.GuardMemberships));

        var later = Snapshot(End.AddMinutes(-1), created.AddMinutes(1), "Published");
        await snapshots.InsertOneAsync(later);
        await members.InsertOneAsync(new() { SnapshotId = later.Id, Uid = "42", GuardLevel = 1, AccompanyDays = 88 });
        using var reopened = await fixture.Admin.SendAsync(HttpMethod.Post, lookupPath, new { uid = "42" });
        reopened.EnsureSuccessStatusCode();
        Assert.Equal(user.GuardMemberships, (await reopened.Content.ReadFromJsonAsync<OperationsAnalyticsUserDetail>())!.GuardMemberships);

        var outsider = await fixture.CreateUserAsync("other-guard-reader@example.test");
        using var grant = await fixture.Admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{outsider.Id}/permissions",
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_LIVE_ARCHIVES });
        grant.EnsureSuccessStatusCode();
        using var browser = fixture.NewBrowser();
        await browser.LoginAsync(outsider.Email, HttpServerFixture.USER_PASSWORD);
        using var denied = await browser.Client.GetAsync(groupsPath);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        var streamer = new Streamer { RoomId = 123, Uid = 100 };
        await fixture.Context.Collection<Streamer>("streamers").InsertOneAsync(streamer);
        using var cleaned = await fixture.Admin.SendAsync(HttpMethod.Post, $"/api/archives/streamers/{streamer.Id}/cleanup",
            new { kind = "guards", beforeUtc = End.AddHours(-1) });
        cleaned.EnsureSuccessStatusCode();
        var cleared = Assert.Single((await fixture.Admin.Client.GetFromJsonAsync<OperationsGuardPage>(groupsPath))!.Items);
        Assert.Equal("Purged", cleared.Status);
        Assert.Empty(cleared.Groups);
        Assert.Equal(historical.FinishedAtUtc, cleared.ObservedAtUtc);
        Assert.False(await members.Find(row => row.SnapshotId == historical.Id).AnyAsync());
        var lookup = await service.ReadMembershipsAsync(job, report, new() { Uid = "42" }, default);
        Assert.Equal("Purged", Assert.Single(lookup.GuardMemberships).Status);
        Assert.Empty(await service.FreezeAsync(job.ReportRooms, created, End, default));

    }

    private static AudienceGuardSnapshot Snapshot(DateTime finished, DateTime published, string state, string streamerUid = "100") =>
        new() { RoomId = 123, StreamerUid = streamerUid, State = state, PublishedAtUtc = published, FinishedAtUtc = finished, IsActive = false };
}
