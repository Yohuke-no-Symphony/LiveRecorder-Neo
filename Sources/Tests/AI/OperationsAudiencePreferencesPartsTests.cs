using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class OperationsAudiencePreferencesPartsTests
{
    [Fact]
    public void PlansSectionsInExistingSampleOrder()
    {
        var metrics = Enumerable.Range(1, 5).Select(index => new AiAudienceEvidence { Id = $"m{index}", Kind = "Metrics" });
        var samples = Enumerable.Range(1, 49).Select(index => new AiAudienceEvidence { Id = $"d{index}", Kind = "Danmu" }).ToArray();
        var input = new AiAudiencePreferencesInput { Language = "ja-JP", Evidence = [.. metrics, .. samples], UsesOriginalDanmu = true };

        var parts = OperationsAudiencePreferencesParts.Plan(input);

        Assert.Equal(new[] { "Room", "Time", "Monetary", "Topic", "Topic", "Topic" }, parts.Select(part => part.Section));
        Assert.Equal(new[] { "m1", "m2", "m5" }, parts[0].Evidence.Select(evidence => evidence.Id));
        Assert.Equal(new[] { "m1", "m3" }, parts[1].Evidence.Select(evidence => evidence.Id));
        Assert.Equal(new[] { "m1", "m4" }, parts[2].Evidence.Select(evidence => evidence.Id));
        Assert.Equal(new[] { 25, 25, 2 }, parts.Skip(3).Select(part => part.Evidence.Count));
        Assert.Equal(samples, parts.Skip(3).SelectMany(part => part.Evidence.Skip(1)));
        Assert.All(parts, part =>
        {
            Assert.Equal("m1", part.Evidence[0].Id);
            Assert.Equal("ja-JP", part.Language);
            Assert.True(part.UsesOriginalDanmu);
        });
    }

    [Fact]
    public void RoutesActivityAndGuardEvidenceWithoutChangingTopicSamples()
    {
        var metrics = Enumerable.Range(1, 9).Select(index => new AiAudienceEvidence { Id = $"m{index}", Kind = "Metrics" });
        var input = new AiAudiencePreferencesInput
        {
            Evidence = [.. metrics, new() { Id = "d1", Kind = "Danmu" }], ArchiveSources = []
        };

        var parts = OperationsAudiencePreferencesParts.Plan(input);

        Assert.Equal(new[] { "m1", "m2", "m5", "m6", "m9" }, parts[0].Evidence.Select(evidence => evidence.Id));
        Assert.Equal(new[] { "m1", "m3", "m7" }, parts[1].Evidence.Select(evidence => evidence.Id));
        Assert.Equal(new[] { "m1", "m4", "m8", "m9" }, parts[2].Evidence.Select(evidence => evidence.Id));
        Assert.Equal(new[] { "m1", "d1" }, parts[3].Evidence.Select(evidence => evidence.Id));
    }

    [Fact]
    public void PlansOneInspectionTopicSectionWithoutPreloadedComments()
    {
        var input = new AiAudiencePreferencesInput
        {
            Evidence = [new() { Id = "m1", Kind = "Metrics" }],
            ArchiveSources = [new() { Id = "source1" }],
            InspectionEnabled = true
        };

        var parts = OperationsAudiencePreferencesParts.Plan(input);

        Assert.Equal(new[] { "Room", "Time", "Monetary", "Topic" }, parts.Select(part => part.Section));
        Assert.All(parts, part =>
        {
            Assert.True(part.InspectionEnabled);
            Assert.Equal("m1", Assert.Single(part.Evidence).Id);
            Assert.Equal(input.ArchiveSources, part.ArchiveSources);
        });
    }

    [Fact]
    public void DeduplicatesFindingsAndKeepsTheGlobalEvidence()
    {
        var input = new AiAudiencePreferencesInput
        {
            Evidence =
            [
                new() { Id = "m1", Kind = "Metrics" },
                new() { Id = "d1", Kind = "Danmu" },
                new() { Id = "d2", Kind = "Danmu" }
            ]
        };
        var topic = new AiAudiencePreferenceFinding { Category = "Topic", Summary = "样本讨论了配乐。", EvidenceIds = ["d1"] };
        var parts = new AiAudiencePreferencesResult[]
        {
            new() { Overview = "本期存在跨房间互动。", Limitations = ["仅覆盖所选日期。"], Findings = [new()
                { Category = "Room", Summary = "存在跨房间互动。", EvidenceIds = ["m1"] }] },
            new() { Overview = "普通弹幕有配乐讨论。", Limitations = ["仅覆盖所选日期。"], Findings = [topic] },
            new() { Overview = "普通弹幕有配乐讨论。", Findings = [topic with { EvidenceIds = ["d2"] }] }
        };

        var report = OperationsAudiencePreferencesParts.Assemble(input, parts);

        Assert.NotNull(report);
        Assert.Equal("本期存在跨房间互动。\n\n普通弹幕有配乐讨论。", report.Overview);
        Assert.Equal("仅覆盖所选日期。", Assert.Single(report.Limitations));
        Assert.Equal(new[] { "Room", "Topic" }, report.Findings.Select(finding => finding.Category));
        Assert.Equal(new[] { "d1", "d2" }, report.Findings[1].EvidenceIds);
    }

    [Fact]
    public void MetricOnlyReportsExplainWhyTopicEvidenceIsMissing()
    {
        var input = new AiAudiencePreferencesInput
        {
            Language = "en-US",
            Evidence = [new() { Id = "m1", Kind = "Metrics" }]
        };
        var part = new AiAudiencePreferencesResult
        {
            Overview = "Recorded room preferences.",
            Findings = [new() { Category = "Room", Summary = "Cross-room engagement was observed.", EvidenceIds = ["m1"] }]
        };

        var report = OperationsAudiencePreferencesParts.Assemble(input, [part]);

        Assert.NotNull(report);
        Assert.Contains("no ordinary chat samples", Assert.Single(report.Limitations), StringComparison.Ordinal);
    }
}
