using System.Text.Json;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Files;

namespace Yohuke.LiveRecorder.AI.Tests;

/// <summary>验证偏好分析证据在模型调用前绑定归档和受众范围。</summary>
public sealed class OperationsAnalyticsAiEvidenceTests
{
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
            await OperationsAnalyticsAiDanmuReader.ReadAsync(reader, archive, query, TimeZoneInfo.Utc, "42", "source",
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
