using System.IO.Compression;
using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.AI.Tests;

/// <summary>验证偏好分析证据在模型调用前绑定归档和受众范围。</summary>
public sealed class OperationsAnalyticsAiEvidenceTests
{
    /// <summary>个人制品的页眉和分片都必须属于冻结 UID，即使另一个 UID 落在同一分片。</summary>
    [Fact]
    public async Task RejectsAnotherUsersArtifactEvenInTheExpectedBucket()
    {
        var input = new OperationsAnalyticsReportInput { Query = new() { Uid = "42" } };
        var summary = new OperationsAnalyticsReport { Query = input.Query, Totals = new() { InteractionUsers = 1 } };
        Assert.True(OperationsAnalyticsReportArtifact.Matches(summary, input));
        Assert.False(OperationsAnalyticsReportArtifact.Matches(summary with { Query = input.Query with { Uid = "298" } }, input));

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var file = File.Create(path))
            {
                using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
                await using var entry = archive.CreateEntry("users/2a.json").Open();
                var users = new[] { new OperationsAnalyticsUserArtifact { Detail = new() { Uid = "298" } } };
                await JsonSerializer.SerializeAsync(entry, users, WorkerProtocol.JsonOptions);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() => OperationsAnalyticsReportArtifact.ReadReportSubjectAsync(path, "42", 1, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidDataException>(() => OperationsAnalyticsReportArtifact.ReadReportSubjectAsync(path, "42", 0, CancellationToken.None));
            var subject = await OperationsAnalyticsReportArtifact.ReadReportSubjectAsync(path, "298", 1, CancellationToken.None);
            Assert.Equal("298", subject?.Detail.Uid);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                archive.GetEntry("users/2a.json")!.Delete();
            }
            Assert.Null(await OperationsAnalyticsReportArtifact.ReadReportSubjectAsync(path, "42", 0, CancellationToken.None));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>只读取当前用户在报表范围内的普通弹幕原文，校验样本长度和归档坐标。</summary>
    [Fact]
    public async Task ReadsOnlyOriginalVisibleInScopeDanmuForTheExpectedUid()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ylr-operations-ai-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "事件.jsonl");
            var start = new DateTime(2026, 4, 10, 14, 0, 0, DateTimeKind.Utc);
            var original = "  配乐讨论 @发言者\nUID:42，https://example.org/id ０００４２  😀  ";
            var longestSample = new string('长', 4092) + "😀继续";
            var superChat = Danmu(4, 400, "42", "金额正文");
            superChat.Kind = "SuperChat";
            RecordedEventEnvelope[] events =
            [
                Danmu(1, 100, "00042", original),
                Danmu(2, 200, "43", "跨 UID 内容"),
                Danmu(3, 300, "42", "EN: translation"),
                superChat,
                Danmu(5, 500, "42", "坐标不符"),
                Danmu(6, 600, "42", longestSample),
                Danmu(7, 700, "42", longestSample + "啊"),
                Danmu(8, 800, "42", "  \t\n"),
                Danmu(9, 24 * 60 * 60 * 1000, "42", "超出报表日期")
            ];
            await File.WriteAllLinesAsync(file, events.Select(item => JsonSerializer.Serialize(item, JsonFiles.Options)));
            var archive = new OperationsAnalyticsArchive(new()
            {
                SessionId = "current-session", Fingerprint = "current", RoomId = 77, StartedAtUtc = start,
                DurationMs = TimeSpan.FromDays(2).TotalMilliseconds, TranslationPattern = "^EN:",
                Sources = [new() { Id = "source", Length = new FileInfo(file).Length, IsAvailable = true }]
            }, new Dictionary<string, string> { ["source"] = file }, "");
            var date = DateOnly.FromDateTime(start);
            var query = new OperationsAnalyticsQuery { RoomIds = ["77"], StartDate = date, EndDate = date };
            var samples = new Dictionary<int, string>();
            var candidates = new[]
            {
                (Reference(events[0], start), 0),
                (Reference(events[0], start) with { Fingerprint = "previous" }, 1),
                (Reference(events[1], start), 2),
                (Reference(events[1], start) with { UserId = "43" }, 3),
                (Reference(events[2], start), 4),
                (Reference(events[3], start), 5),
                (Reference(events[4], start) with { Sample = new("source", 5, 501, start.AddMilliseconds(501), 14) }, 6),
                (Reference(events[5], start), 7),
                (Reference(events[6], start), 8),
                (Reference(events[7], start), 9),
                (Reference(events[8], start), 10)
            };

            using var reader = new EventArchiveReader();
            var range = OperationsAnalyticsCalendar.RangeUtc(query, TimeZoneInfo.Utc);
            await OperationsAnalyticsAiDanmuReader.ReadAsync(reader, archive, range, TimeZoneInfo.Utc, "42", "source",
                candidates, samples, CancellationToken.None);

            Assert.Equal(2, samples.Count);
            Assert.Equal(original, samples[0]);
            Assert.Equal(longestSample, samples[7]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>凌晨发言在运营日内可被预置取样，冻结区间两端沿用左闭右开的口径。</summary>
    [Fact]
    public async Task ReadsOvernightDanmuWithinTheFrozenOperatingDay()
    {
        var directory = Directory.CreateTempSubdirectory("ylr-operations-day-").FullName;
        try
        {
            var start = new DateTime(2026, 4, 10, 5, 59, 59, DateTimeKind.Utc);
            var fromUtc = start.AddSeconds(1);
            var toUtc = fromUtc.AddDays(1);
            var file = Path.Combine(directory, "事件.jsonl");
            var events = new[]
            {
                Danmu(1, 999, "42", "切日之前"),
                Danmu(2, 1000, "42", "运营日起点"),
                Danmu(3, (fromUtc.AddHours(20) - start).TotalMilliseconds, "42", "次日凌晨"),
                Danmu(4, (toUtc - start).TotalMilliseconds, "42", "下一运营日起点")
            };
            await File.WriteAllLinesAsync(file, events.Select(item => JsonSerializer.Serialize(item, JsonFiles.Options)));
            var archive = new OperationsAnalyticsArchive(new()
            {
                SessionId = "current-session", Fingerprint = "current", RoomId = 77, StartedAtUtc = start,
                DurationMs = TimeSpan.FromDays(2).TotalMilliseconds, TranslationPattern = "^EN:",
                Sources = [new() { Id = "source", Length = new FileInfo(file).Length, IsAvailable = true }]
            }, new Dictionary<string, string> { ["source"] = file }, "");
            var input = new OperationsAnalyticsReportInput { FromUtc = fromUtc, ToUtc = toUtc };
            var samples = new Dictionary<int, string>();
            using var reader = new EventArchiveReader();

            await OperationsAnalyticsAiDanmuReader.ReadAsync(reader, archive, OperationsAnalyticsCalendar.RangeUtc(input),
                TimeZoneInfo.Utc, "42", "source", events.Select((item, index) => (Reference(item, start), index)),
                samples, CancellationToken.None);

            Assert.Equal(new[] { 1, 2 }, samples.Keys.Order());
            Assert.Equal("次日凌晨", samples[2]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>个人指标不携带群体行为或用户标识，并以本地化房间代号表示房间。</summary>
    [Fact]
    public void PersonalMetricsContainOnlyTheSelectedUsersObservedBehavior()
    {
        var report = new OperationsAnalyticsReport
        {
            Query = new() { RoomIds = ["665532", "665533"], StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 2) },
            Totals = new() { InteractionUsers = 720063, ObservedAmount = 912886 },
            ExclusiveUsers = 720061,
            Rooms = [new() { RoomId = "665533", Metrics = new() { InteractionUsers = 720063 } }],
            InteractionsByHour = { [8] = 903449 }
        };
        var user = new OperationsAnalyticsUserDetail
        {
            Uid = "690121", Metrics = new() { InteractionUsers = 1, PayingUsers = 1, ObservedAmount = 5 },
            Rooms = [new() { RoomId = "665533", Metrics = new() { DanmuCount = 3 } }],
            InteractionsByHour = { [8] = 3 }
        };
        var aliases = OperationsAnalyticsAiEvidenceMetrics.RoomAliases(report, "ja-JP");
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, user, [], aliases, "ja-JP");

        Assert.Contains("ルーム 2", evidence.Single(item => item.Id == "m2").Text, StringComparison.Ordinal);
        Assert.Equal(4, evidence.Count);
        var text = string.Join(' ', evidence.Select(item => item.Text));
        Assert.Contains("\"observedAmount\":5", text, StringComparison.Ordinal);
        foreach (var privateValue in new[] { "690121", "665532", "665533", "720063", "720061", "912886", "903449" })
        {
            Assert.DoesNotContain(privateValue, text, StringComparison.Ordinal);
        }
    }

    /// <summary>个人证据使用房间代号，并保留平台的零天值、未知值及观测日期。</summary>
    [Fact]
    public void PersonalGuardEvidencePreservesReportedDaysAndRecordedPayments()
    {
        var observedAt = new DateTime(2026, 4, 10, 20, 0, 0, DateTimeKind.Utc);
        var report = new OperationsAnalyticsReport { Query = new() { RoomIds = ["665532", "665533"] } };
        var user = new OperationsAnalyticsUserDetail
        {
            Uid = "9007199254740993",
            GuardMemberships =
            [
                new("665532", "guard-snapshot-a", observedAt, 3, 0, "Observed", 1, 138m),
                new("665533", "guard-snapshot-b", observedAt, null, null, "NotListed", 2, 50m),
                new("100066", "guard-snapshot-private", observedAt, 1, 444, "Observed", 0, 0)
            ]
        };
        var aliases = OperationsAnalyticsAiEvidenceMetrics.RoomAliases(report, "en-US");
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, user, [], aliases, "en-US")
            .Single(item => item.Id == OperationsAnalyticsAiEvidenceMetrics.GUARD_MEMBERSHIP_EVIDENCE_ID);

        Assert.DoesNotContain(user.Uid, evidence.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("guard-snapshot-private", evidence.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("665532", evidence.Text, StringComparison.Ordinal);
        using var snapshot = JsonDocument.Parse(evidence.Text);
        var data = snapshot.RootElement;
        Assert.Equal("BilibiliGuardRoster", data.GetProperty("source").GetString());
        Assert.Contains("consecutive membership", data.GetProperty("guidance").GetString(), StringComparison.Ordinal);
        Assert.Equal(2, data.GetProperty("scopedRooms").GetInt32());
        var rooms = data.GetProperty("rooms").EnumerateArray().ToArray();
        Assert.Equal("Room 1", rooms[0].GetProperty("room").GetString());
        Assert.Equal("guard-snapshot-a", rooms[0].GetProperty("snapshotId").GetString());
        Assert.Equal(observedAt, rooms[0].GetProperty("observedAtUtc").GetDateTime());
        Assert.Equal(0, rooms[0].GetProperty("accompanyDays").GetInt32());
        Assert.Equal(138m, rooms[0].GetProperty("guardAmount").GetDecimal());
        Assert.Equal("NotListed", rooms[1].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, rooms[1].GetProperty("guardLevel").ValueKind);
        Assert.Equal(JsonValueKind.Null, rooms[1].GetProperty("accompanyDays").ValueKind);
        Assert.Equal(2, rooms[1].GetProperty("guardCount").GetInt64());
    }

    /// <summary>群体证据沿用冻结分组值，并明确房间证据的截取范围。</summary>
    [Fact]
    public void GroupGuardEvidenceUsesFrozenCohortsAndBoundedRooms()
    {
        var roomIds = Enumerable.Range(800001, 8).Select(id => id.ToString()).ToArray();
        var report = new OperationsAnalyticsReport { Query = new() { RoomIds = roomIds } };
        var observedAt = new DateTime(2026, 4, 10, 20, 0, 0, DateTimeKind.Utc);
        var rooms = roomIds.Select((roomId, index) => new OperationsGuardRoom(roomId, "snapshot-" + index,
            observedAt, index == 0 ? "Stale" : "Observed", index,
            [new(3, index, 0, index == 0 ? null : 0m, 0, 0m), new(null, 8, 2, 0.25m, 2, 299m)])).ToArray();
        var aliases = OperationsAnalyticsAiEvidenceMetrics.RoomAliases(report, "zh-CN");
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, null, [], aliases, "zh-CN", guardRooms: rooms)
            .Single(item => item.Id == OperationsAnalyticsAiEvidenceMetrics.GUARD_MEMBERSHIP_EVIDENCE_ID);

        Assert.DoesNotContain(roomIds[^1], evidence.Text, StringComparison.Ordinal);
        using var snapshot = JsonDocument.Parse(evidence.Text);
        Assert.Equal(8, snapshot.RootElement.GetProperty("scopedRooms").GetInt32());
        var shown = snapshot.RootElement.GetProperty("rooms").EnumerateArray().ToArray();
        Assert.Equal(6, shown.Length);
        Assert.Equal("直播间 8", shown[0].GetProperty("room").GetString());
        Assert.Equal("snapshot-7", shown[0].GetProperty("snapshotId").GetString());
        Assert.Equal(7, shown[0].GetProperty("coveredUsers").GetInt64());
        var group = shown[0].GetProperty("groups").EnumerateArray()
            .Single(entry => entry.GetProperty("guardLevel").ValueKind == JsonValueKind.Null);
        Assert.Equal(0.25m, group.GetProperty("payingRate").GetDecimal());
        Assert.Equal(299m, group.GetProperty("guardAmount").GetDecimal());
    }

    /// <summary>新报表证据复用图表数字和归档坐标，个人分析只获得个人活动统计。</summary>
    [Fact]
    public void PublishedActivityEvidenceKeepsNumbersAndSampleLocations()
    {
        var start = new DateTime(2026, 4, 10, 20, 0, 0, DateTimeKind.Utc);
        var date = DateOnly.FromDateTime(start);
        var first = Reference(Danmu(1, 100, "42", "第一条"), start);
        var last = Reference(Danmu(2, 250, "42", "末条"), start.AddMinutes(2)) with
        {
            SessionId = "another-session", RoomId = "78"
        };
        var sources = new Dictionary<string, AiAudienceArchiveSource>
        {
            [first.SessionId] = new() { Id = "0", Room = "Room 1", StartedAtUtc = start },
            [last.SessionId] = new() { Id = "1", Room = "Room 2", StartedAtUtc = start.AddMinutes(2) }
        };
        var report = new OperationsAnalyticsReport
        {
            Query = new()
            {
                RoomIds = ["77", "78"], StartDate = date, EndDate = date,
                Parameters = new() { OperatingDayStartMinute = 330, CrossRoomWindowMinutes = 4 }
            },
            FromUtc = start.Date.AddHours(5.5),
            ToUtc = start.Date.AddDays(1).AddHours(5.5),
            ActivityInsights = new()
            {
                CrossRoomOverlaps = [new() { RoomId = "77", OtherRoomId = "78", Users = 4 }],
                Rooms =
                [
                    new("77", 11, new(3, 6, 7, new(3, 2)), new(8, 10, 11, new(5, 1))),
                    new("78", 6, new(2, 2, 2, new(2, 0)), new(4, 4, 4, new(2, 2)))
                ],
                Revisit = new(12, 5), Continuous = [new(0, 15, 6, 4)],
                StickinessPayments = [new("1", 14, new(3, 52.75m), new(2, 17), new(0, 0))]
            }
        };
        var aliases = OperationsAnalyticsAiEvidenceMetrics.RoomAliases(report, "en-US");
        var evidence = OperationsAnalyticsAiEvidenceMetrics.Build(report, null, [], aliases, "en-US",
            [new("CrossRoom", date, first, last), new("Continuous", date, first, last)], sources);
        using var window = JsonDocument.Parse(evidence.Single(item => item.Id == "m1").Text);
        Assert.Equal(330, window.RootElement.GetProperty("operatingDayStartMinute").GetInt32());
        Assert.Equal(report.ToUtc, window.RootElement.GetProperty("toUtc").GetDateTime());
        using var room = JsonDocument.Parse(evidence.Single(item => item.Id == "m6").Text);
        var pair = room.RootElement.GetProperty("pairs")[0];
        Assert.Equal("Room 1", pair.GetProperty("room").GetString());
        Assert.Equal(4, pair.GetProperty("users").GetInt64());
        Assert.Equal(11, pair.GetProperty("roomSpeakingUsers").GetInt64());
        var sample = room.RootElement.GetProperty("samples")[0];
        Assert.Equal(120150, sample.GetProperty("spanMs").GetDouble());
        Assert.Equal("1", sample.GetProperty("last").GetProperty("sourceId").GetString());
        Assert.Equal(250, sample.GetProperty("last").GetProperty("offsetMs").GetDouble());
        Assert.DoesNotContain("another-session", room.RootElement.GetRawText(), StringComparison.Ordinal);
        using var time = JsonDocument.Parse(evidence.Single(item => item.Id == "m7").Text);
        Assert.Equal(5, time.RootElement.GetProperty("revisit").GetProperty("returningUsers").GetInt64());
        Assert.Equal(6, time.RootElement.GetProperty("continuous")[0].GetProperty("segments").GetInt64());
        using var payment = JsonDocument.Parse(evidence.Single(item => item.Id == "m8").Text);
        Assert.Equal(52.75m, payment.RootElement.GetProperty("stickinessPayments")[0]
            .GetProperty("superChat").GetProperty("observedAmount").GetDecimal());

        var personal = OperationsAnalyticsAiEvidenceMetrics.Build(report, new() { Uid = "42", Activity = new() { ActiveDays = 3 } },
            [], aliases, "en-US");
        Assert.DoesNotContain(personal, item => item.Id == "m8");
        Assert.Contains("\"activeDays\":3", personal.Single(item => item.Id == "m7").Text, StringComparison.Ordinal);
        Assert.DoesNotContain("roomCohorts", personal.Single(item => item.Id == "m7").Text, StringComparison.Ordinal);
    }

    /// <summary>模型结果不能引用未知证据、缺失引用或用纯指标支持话题偏好。</summary>
    [Fact]
    public void ReportValidationRequiresValidEvidenceAndExplainsInsufficientSamples()
    {
        var input = new AiAudiencePreferencesInput
        {
            Evidence = [new() { Id = "m1", Kind = "Metrics" }, new() { Id = "d1", Kind = "Danmu" }]
        };
        var finding = new AiAudiencePreferenceFinding { Category = "Topic", Summary = "常讨论配乐", EvidenceIds = ["d1"] };
        var result = new AiAudiencePreferencesResult { Overview = "该时段偏好", Findings = [finding] };

        Assert.True(AiAudiencePreferencesValidation.IsValid(result, input));
        Assert.False(AiAudiencePreferencesValidation.IsValid(result with { Findings = [finding with { EvidenceIds = ["d2"] }] }, input));
        Assert.False(AiAudiencePreferencesValidation.IsValid(result with { Findings = [finding with { EvidenceIds = ["m1"] }] }, input));
        Assert.False(AiAudiencePreferencesValidation.IsValid(result with { Findings = [finding with { EvidenceIds = ["d1", "d1"] }] }, input));
        Assert.False(AiAudiencePreferencesValidation.IsValid(result with { Findings = [finding with { EvidenceIds = [] }] }, input));

        var aggregateOnly = input with { Evidence = [input.Evidence[0]] };
        var aggregateResult = result with { Findings = [finding with { Category = "Time", EvidenceIds = ["m1"] }] };
        Assert.False(AiAudiencePreferencesValidation.IsValid(aggregateResult, aggregateOnly));
        Assert.True(AiAudiencePreferencesValidation.IsValid(aggregateResult with { Limitations = ["暂无有效弹幕样本"] }, aggregateOnly));

        var historicResult = result with { Findings = [finding with { Category = "Monetary" }] };
        Assert.True(AiAudiencePreferencesValidation.IsValid(historicResult, input));
        Assert.False(AiAudiencePreferencesValidation.IsValid(historicResult, input with { ArchiveSources = [] }));
    }

    private static RecordedEventEnvelope Danmu(long sequence, double offsetMs, string uid, string text) => new()
    {
        Kind = "Danmu", Sequence = sequence, OffsetMs = offsetMs, UserId = uid, UserName = "发言者", Text = text
    };

    private static OperationsAnalyticsEvidenceReference Reference(RecordedEventEnvelope item, DateTime start) => new()
    {
        SessionId = "current-session", Fingerprint = "current", RoomId = "77", UserId = "42",
        Sample = new("source", item.Sequence, item.OffsetMs, start.AddMilliseconds(item.OffsetMs), start.AddMilliseconds(item.OffsetMs).Hour)
    };
}
