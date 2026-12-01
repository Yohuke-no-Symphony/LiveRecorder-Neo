using System.Text.Json.Nodes;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class AiAudienceSectionRunnerTests
{
    [Fact]
    public async Task ContinuesAfterTruncationWithAcceptedFindingAndSingleTurnSettlement()
    {
        var checkpoint = new AiTestCheckpoint();
        var job = CreateJob();
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                    Assert.Equal("m1", ToolResponse(messages)["items"]![0]!["id"]!.GetValue<string>());
                    return UseTool("submit_audience_finding", """{"summary":"午间互动集中","evidenceIds":["m1"]}""");
                case 3:
                    throw new AiProviderException("AI_OUTPUT_LIMIT_REACHED", true, 80, 2048);
                case 4:
                    Assert.Equal(2, messages.Count);
                    Assert.Equal(1, Handoff(messages)["savedFindings"]!.GetValue<int>());
                    Assert.Null(Handoff(messages)["nextEvidenceCursor"]);
                    Assert.Equal(140, checkpoint.Memories[^1].AudienceSection!.SubmissionLength);
                    return UseTool("get_audience_section_state", "{}");
                case 5:
                    Assert.Equal("午间互动集中", ToolResponse(messages)["finding"]!["summary"]!.GetValue<string>());
                    return UseTool("finish_audience_section", """{"overview":"午间的活动较多。","limitations":[]}""");
                default:
                    throw new InvalidOperationException("Unexpected model request.");
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateInput(), "", checkpoint, default);

        Assert.Equal("Completed", job.State);
        Assert.True(job.Result.IsComplete);
        Assert.Equal("m1", Assert.Single(Assert.Single(job.Result.AudiencePreferences!.Findings).EvidenceIds));
        Assert.Equal(5, job.ModelRequests);
        Assert.Equal(4, job.ToolCalls);
        Assert.Equal(2048 + 4 * 20, job.CompletionTokens);
        Assert.All(client.OutputLimits, limit => Assert.Equal(2048, limit));
        Assert.Equal(2, Assert.Single(checkpoint.Saved, saved => saved.ModelRequests == 2 && !saved.RequestInFlight).ToolCalls);
        Assert.Equal(1, job.Context.ContextCompactions);
    }

    [Fact]
    public async Task RequiresDeliveredReferencesAndReturnsToolValidationFeedback()
    {
        var job = CreateJob();
        var input = CreateInput() with
        {
            Section = "Topic",
            Evidence = [new() { Id = "d1", Kind = "Danmu", Label = "12:00", Text = "讨论了下午的活动" }]
        };
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("submit_audience_finding", """{"summary":"还未看到的讨论","evidenceIds":["d1"]}""");
                case 2:
                    Assert.Equal("evidenceIds", ToolResponse(messages)["field"]!.GetValue<string>());
                    Assert.Equal("call", messages[^1]!["tool_call_id"]!.GetValue<string>());
                    return UseTool("read_audience_evidence", "{}");
                case 3:
                    return UseTool("submit_audience_finding", """{"summary":"观众讨论了下午的活动","evidenceIds":["d1"]}""");
                case 4:
                    return UseTool("finish_audience_section", """{"overview":"弹幕样本提及活动。","limitations":[]}""");
                default:
                    throw new InvalidOperationException("Unexpected model request.");
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", new AiTestCheckpoint(), default);

        Assert.Equal("Completed", job.State);
        var finding = Assert.Single(job.Result.AudiencePreferences!.Findings);
        Assert.Equal("Topic", finding.Category);
        Assert.Equal("观众讨论了下午的活动", finding.Summary);
        Assert.Equal(3, job.ToolCalls);
        Assert.DoesNotContain("list_audience_archives", client.ToolNames);
        Assert.DoesNotContain("read_audience_archive", client.ToolNames);
    }

    [Fact]
    public async Task ChoosesArchivedSessionsAndKindsAndCitesOnlyDeliveredAudienceComments()
    {
        var job = CreateJob();
        var input = CreateArchiveInput(5) with
        {
            Evidence =
            [
                .. Enumerable.Range(1, 4).Select(index => new AiAudienceEvidence
                {
                    Id = "m" + index, Kind = "Metrics", Label = "互动次数", Text = "统计"
                }),
                new() { Id = "optional", Kind = "Danmu", Label = "预览", Text = "可选的原文预览" }
            ]
        };
        var translation = ArchiveEvidence("a123456789012345678901234", "Translation", "source5", "同传记录");
        var comment = ArchiveEvidence("a223456789012345678901234", "SuperChat", "source5", "讨论晚间活动") with { Amount = 30m };
        var checkpoint = new AiTestCheckpoint();
        var queries = new List<AiAudienceArchiveQuery>();
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    Assert.Equal(4, Handoff(messages)["requiredEvidenceCount"]!.GetValue<int>());
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                    Assert.Equal(4, ToolResponse(messages)["nextCursor"]!.GetValue<int>());
                    return UseTool("list_audience_archives", "{}");
                case 3:
                    Assert.Equal(4, ToolResponse(messages)["items"]!.AsArray().Count);
                    Assert.Equal(4, ToolResponse(messages)["nextCursor"]!.GetValue<int>());
                    return UseTool("list_audience_archives", """{"cursor":4}""");
                case 4:
                    Assert.Equal("source5", Assert.Single(ToolResponse(messages)["items"]!.AsArray())!["id"]!.GetValue<string>());
                    return SubmitTopic(comment.Id);
                case 5:
                    Assert.Equal("evidenceIds", ToolResponse(messages)["field"]!.GetValue<string>());
                    return ReadArchive("source5", "Translation");
                case 6:
                    Assert.Equal(translation.Id, ToolResponse(messages)["items"]![0]!["id"]!.GetValue<string>());
                    Assert.Null(ToolResponse(messages)["revision"]);
                    return SubmitTopic(translation.Id);
                case 7:
                    Assert.Equal("evidenceIds", ToolResponse(messages)["field"]!.GetValue<string>());
                    return UseTool("read_audience_archive",
                        """{"sourceId":"source5","kind":"SuperChat","fromMs":1000,"toMs":5000,"search":" 活动 ","limit":2}""");
                case 8:
                    Assert.Equal(comment.Amount, ToolResponse(messages)["items"]![0]!["amount"]!.GetValue<decimal>());
                    Assert.Equal("source5", ToolResponse(messages)["items"]![0]!["sourceId"]!.GetValue<string>());
                    return SubmitTopic(comment.Id, translation.Id);
                case 9:
                    return UseTool("finish_audience_section", """{"overview":"有观众提到了晚间活动。","limitations":[]}""");
                default:
                    throw new InvalidOperationException("Unexpected model request.");
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", checkpoint, default, (query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(new AiAudienceArchivePage
            {
                Items = [query.Kind == "Translation" ? translation : comment], Revision = "source5-revision"
            });
        });

        Assert.Equal("Completed", job.State);
        Assert.Contains("list_audience_archives", client.ToolNames);
        Assert.Contains("read_audience_archive", client.ToolNames);
        Assert.DoesNotContain("find_hotspots", client.ToolNames);
        Assert.DoesNotContain("get_session_metrics", client.ToolNames);
        Assert.Equal(new[] { comment.Id, translation.Id }, Assert.Single(job.Result.AudiencePreferences!.Findings).EvidenceIds);
        Assert.Equal(7, job.ToolCalls);
        Assert.Equal(4, checkpoint.Memories[^1].AudienceSection!.EvidenceReadCount);
        Assert.Collection(queries, query => Assert.Equal("Translation", query.Kind), query =>
        {
            Assert.Equal("SuperChat", query.Kind);
            Assert.Equal("活动", query.Search);
            Assert.Equal(2, query.Limit);
            Assert.Equal(1000, query.FromMs);
            Assert.Equal(5000, query.ToMs);
        });
    }

    [Fact]
    public async Task ContinuesThroughEmptyArchivePagesAndAllowsChangingThePageSize()
    {
        var job = CreateJob();
        var comment = ArchiveEvidence("a123456789012345678901234", "Danmu", "source1", "终于找到一条相关弹幕");
        var queries = new List<AiAudienceArchiveQuery>();
        var checkpoint = new AiTestCheckpoint();
        var client = new AiTestChatClient((request, messages) =>
        {
            if (request == 1)
            {
                return UseTool("read_audience_evidence", "{}");
            }
            if (request == 2)
            {
                return ReadArchive("source1", "Danmu", 0);
            }
            var response = ToolResponse(messages);
            if (response["nextCursor"] is { } next)
            {
                Assert.Empty(response["items"]!.AsArray());
                return ReadArchive("source1", "Danmu", next.GetValue<int>(), 2);
            }
            return response["items"] is not null
                ? SubmitTopic(comment.Id)
                : UseTool("finish_audience_section", """{"overview":"有限的普通弹幕提到了活动。","limitations":["匹配样本有限。"]}""");
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateArchiveInput(), "", checkpoint, default, (query, _) =>
        {
            queries.Add(query);
            var cursor = query.Cursor ?? 0;
            return Task.FromResult(cursor < 8
                ? new AiAudienceArchivePage { NextCursor = cursor + 2, Revision = "stable" }
                : new AiAudienceArchivePage { Items = [comment], Revision = "stable" });
        });

        Assert.Equal("Completed", job.State);
        Assert.Equal(new int?[] { null, 2, 4, 6, 8 }, queries.Select(query => query.Cursor));
        Assert.Equal(new[] { 4, 2, 2, 2, 2 }, queries.Select(query => query.Limit));
        Assert.Equal(0, job.Context.ProgressRecoveries);
        Assert.Equal(comment, Assert.Single(checkpoint.Memories[^1].AudienceSection!.ArchiveEvidence!));
    }

    [Fact]
    public async Task InspectsHotspotsAndMetricsThenContinuesPastTwentyFourArchivePages()
    {
        var job = CreateJob();
        var checkpoint = new AiTestCheckpoint();
        var archiveQueries = new List<AiAudienceArchiveQuery>();
        var inspectionQueries = new List<AiSessionInspectionQuery>();
        var comment = ArchiveEvidence("a123456789012345678901234", "Danmu", "source1", "讨论晚间活动");
        var metrics = new AiAudienceEvidence
        {
            Id = "m2", Kind = "Metrics", SourceId = "source1", OffsetMs = 1000, Label = "场次时段", Text = "该时段有 12 位用户发言"
        };
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                    return UseTool("find_hotspots", "{}");
                case 3:
                    Assert.Equal(12, ToolResponse(messages)["windows"]![0]!["danmuUsers"]!.GetValue<int>());
                    return UseTool("find_hotspots", """{"sourceId":"source1","baseline":true}""");
                case 4:
                    Assert.Equal(2, ToolResponse(messages)["windows"]![0]!["danmuUsers"]!.GetValue<int>());
                    return UseTool("get_session_metrics", """{"sourceId":"source1","fromMs":1000,"toMs":5000}""");
                case 5:
                    Assert.Equal(metrics.Id, ToolResponse(messages)["evidenceId"]!.GetValue<string>());
                    Assert.Null(ToolResponse(messages)["evidence"]);
                    return ReadArchive("source1", "Danmu", limit: 40);
                case 30:
                    Assert.Equal(comment.Text, ToolResponse(messages)["items"]![0]!["text"]!.GetValue<string>());
                    return SubmitTopic(comment.Id, metrics.Id);
                case 31:
                    return UseTool("finish_audience_section", """{"overview":"讨论集中在晚间活动。","limitations":[]}""");
                default:
                    var response = ToolResponse(messages);
                    Assert.Empty(response["items"]!.AsArray());
                    return ReadArchive("source1", "Danmu", response["nextCursor"]!.GetValue<int>(), limit: 40);
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateArchiveInput() with { InspectionEnabled = true },
            "", checkpoint, default, (query, _) =>
            {
                archiveQueries.Add(query);
                var read = archiveQueries.Count;
                return Task.FromResult(read < 25
                    ? new AiAudienceArchivePage { NextCursor = read, Revision = "fixed" }
                    : new AiAudienceArchivePage { Items = [comment], Revision = "fixed" });
            },
            (query, _) =>
            {
                inspectionQueries.Add(query);
                return Task.FromResult(query.Kind == AiSessionInspectionQuery.METRICS
                    ? new AiSessionInspectionPage
                    {
                        SourceId = "source1", FromMs = 1000, ToMs = 5000, Revision = "fixed", Evidence = metrics,
                        Buckets = [new() { OffsetMs = 1000, DurationMs = 4000, DanmuCount = 24 }]
                    }
                    : new AiSessionInspectionPage
                    {
                        SourceId = query.SourceId, Revision = "fixed", SourceCount = 1, AvailableSourceCount = 1,
                        Windows = query.Baseline ? [new("source1", 5000, 8000, 6000, 2, 3)] : [new("source1", 1000, 5000, 2000, 12, 24)]
                    });
            });

        Assert.Equal("Completed", job.State);
        Assert.Equal(0, job.Context.ProgressRecoveries);
        Assert.Equal(25, archiveQueries.Count);
        Assert.All(archiveQueries, query => Assert.Equal(40, query.Limit));
        Assert.Equal(new[] { "Hotspots", "Hotspots", "Metrics" }, inspectionQueries.Select(query => query.Kind));
        Assert.Equal(new[] { comment.Id, metrics.Id }, Assert.Single(job.Result.AudiencePreferences!.Findings).EvidenceIds);
        var section = checkpoint.Memories[^1].AudienceSection!;
        Assert.Equal(new[] { metrics with { Text = "" }, comment with { Text = "" } }, section.ArchiveEvidence);
        Assert.All(section.ArchiveReads!, read => Assert.Empty(read.Page.Items));
        Assert.All(section.InspectionReads!, read => Assert.Null(read.Evidence));
    }

    [Fact]
    public async Task ReadingTwoDeliveredArchivePagesTogetherDoesNotAdvanceProgress()
    {
        var job = CreateJob();
        var checkpoint = new AiTestCheckpoint();
        var client = new AiTestChatClient((request, _) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                    return ReadArchive("source1", "Danmu", limit: 1);
                case 3:
                    return ReadArchive("source1", "Danmu", cursor: 1, limit: 1);
                case 4:
                    return ReadArchive("source1", "Danmu", limit: 2);
                case 5:
                    Assert.Equal(1, checkpoint.Memories[^1].NoProgressRounds);
                    return UseTool("finish_audience_section", """{"overview":"本时段未发现话题。","limitations":["已读窗口无弹幕。"]}""");
                default:
                    throw new InvalidOperationException("Unexpected model request.");
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateArchiveInput() with { InspectionEnabled = true },
            "", checkpoint, default, (query, _) => Task.FromResult(new AiAudienceArchivePage
            {
                NextCursor = (query.Cursor ?? 0) + query.Limit, Revision = "fixed"
            }));

        Assert.Equal("Completed", job.State);
        Assert.Equal(3, checkpoint.Memories[^1].AudienceSection!.ArchiveReads!.Count);
    }

    [Fact]
    public async Task ShortensAnUndeliveredMetricsPageWhenItsConversationIsTooLarge()
    {
        var job = CreateJob();
        var input = CreateArchiveInput() with { InspectionEnabled = true, Section = "Time" };
        var checkpoint = new AiTestCheckpoint();
        var limits = new List<int?>();
        var metrics = new AiAudienceEvidence { Id = "m2", Kind = "Metrics", SourceId = "source1", OffsetMs = 0, Text = "统计证据" };
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                case 6:
                    return UseTool("get_session_metrics", """{"sourceId":"source1","limit":12}""");
                case 3:
                case 4:
                    throw new AiProviderException("AI_CONTEXT_LENGTH_EXCEEDED");
                case 5:
                    Assert.Equal(6, Handoff(messages)["sessionInspection"]!["retryQuery"]!["limit"]!.GetValue<int>());
                    Assert.Null(checkpoint.Memories[^1].AudienceSection!.ArchiveEvidence);
                    return SubmitTopic(metrics.Id);
                case 7:
                    Assert.Equal(metrics.Id, ToolResponse(messages)["evidenceId"]!.GetValue<string>());
                    return SubmitTopic(metrics.Id);
                case 8:
                    return UseTool("finish_audience_section", """{"overview":"已核对时段统计。","limitations":[]}""");
                default:
                    throw new InvalidOperationException("Unexpected model request.");
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", checkpoint, default, inspectionReader: (query, _) =>
        {
            limits.Add(query.Limit);
            return Task.FromResult(new AiSessionInspectionPage
            {
                SourceId = "source1", FromMs = 0, ToMs = 60_000, Revision = "stable", Evidence = metrics,
                Buckets = [new() { OffsetMs = 0, DurationMs = 60_000, DanmuCount = 10 }]
            });
        });

        Assert.Equal("Completed", job.State);
        Assert.Equal(new int?[] { 12, 6 }, limits);
        Assert.Equal(metrics.Id, Assert.Single(Assert.Single(job.Result.AudiencePreferences!.Findings).EvidenceIds));
        Assert.Null(checkpoint.Memories[^1].AudienceSection!.PendingInspectionRead);
    }

    [Fact]
    public async Task RedeliversDiscardedArchivePageFromItsCursorAndRestoresFinishedEvidence()
    {
        var job = CreateJob();
        var input = CreateArchiveInput();
        var comment = ArchiveEvidence("a123456789012345678901234", "Danmu", "source1", "讨论晚间活动");
        var checkpoint = new AiTestCheckpoint();
        var queries = new List<AiAudienceArchiveQuery>();
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                    return ReadArchive("source1", "Danmu");
                case 3:
                    Assert.Equal(7, ToolResponse(messages)["nextCursor"]!.GetValue<int>());
                    return ReadArchive("source1", "Danmu", 7);
                case 4:
                case 5:
                    throw new AiProviderException("AI_CONTEXT_LENGTH_EXCEEDED");
                case 6:
                    Assert.Equal(2, messages.Count);
                    Assert.Equal(7, Handoff(messages)["archive"]!["retryQuery"]!["cursor"]!.GetValue<int>());
                    Assert.Null(checkpoint.Memories[^1].AudienceSection!.ArchiveEvidence);
                    return SubmitTopic(comment.Id);
                case 7:
                    Assert.Equal("evidenceIds", ToolResponse(messages)["field"]!.GetValue<string>());
                    return ReadArchive("source1", "Danmu", 7);
                case 8:
                    Assert.Equal(comment.Id, ToolResponse(messages)["items"]![0]!["id"]!.GetValue<string>());
                    return SubmitTopic(comment.Id);
                case 9:
                    return UseTool("finish_audience_section", """{"overview":"普通弹幕提到了活动。","limitations":[]}""");
                default:
                    throw new InvalidOperationException("Unexpected model request.");
            }
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", checkpoint, default, (query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(query.Cursor is null
                ? new AiAudienceArchivePage { NextCursor = 7, Revision = "stable" }
                : new AiAudienceArchivePage { Items = [comment], Revision = "stable" });
        });

        Assert.Equal("Completed", job.State);
        Assert.Equal(new int?[] { null, 7, 7 }, queries.Select(query => query.Cursor));
        Assert.Equal(queries[1] with { Limit = 2 }, queries[2]);
        Assert.Equal(comment, Assert.Single(checkpoint.Memories[^1].AudienceSection!.ArchiveEvidence!));
        Assert.Null(checkpoint.Memories[^1].AudienceSection!.PendingArchiveRead);

        job.State = "Running";
        var afterRestart = new AiTestChatClient((_, _) => throw new InvalidOperationException("A finished section must be restored without a model request."));
        await new AiAudiencePreferencesRunner(afterRestart).RunAsync(job, input, "", checkpoint, default);
        Assert.Equal("Completed", job.State);
        Assert.Equal(0, afterRestart.Calls);
    }

    [Fact]
    public async Task OversizedSingleArchiveRecordLetsTheModelFinishWithoutRereadingTheSamePage()
    {
        var job = CreateJob();
        var input = CreateArchiveInput();
        var reads = 0;
        var checkpoint = new AiTestCheckpoint();
        var client = new AiTestChatClient((request, messages) =>
        {
            switch (request)
            {
                case 1:
                    return UseTool("read_audience_evidence", "{}");
                case 2:
                    return ReadArchive("source1", "Danmu", limit: 1);
                case 3:
                case 4:
                    throw new AiProviderException("AI_CONTEXT_LENGTH_EXCEEDED");
                case 5:
                    Assert.Equal("AI_CONTEXT_LENGTH_EXCEEDED", Handoff(messages)["archive"]!["error"]!.GetValue<string>());
                    return ReadArchive("source1", "Danmu", limit: 1);
                case 6:
                    Assert.Equal("AI_CONTEXT_LENGTH_EXCEEDED", ToolResponse(messages)["error"]!.GetValue<string>());
                    return UseTool("finish_audience_section", """{"overview":"仅完成统计核对。","limitations":["正文超出当前上下文容量。"]}""");
                default:
                    throw new InvalidOperationException("The same oversized page must not lead to another model round.");
            }
        });
        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", checkpoint, default, (_, _) =>
        {
            reads++;
            return Task.FromResult(new AiAudienceArchivePage
            {
                Items = [ArchiveEvidence("a123456789012345678901234", "Danmu", "source1", "完整正文")], Revision = "stable"
            });
        });

        Assert.Equal(1, reads);
        Assert.Equal("Completed", job.State);
        Assert.Null(checkpoint.Memories[^1].AudienceSection!.ArchiveEvidence);
    }

    [Fact]
    public async Task ContextCompactionRedeliversEvidenceWhenThePendingPageWouldNotFit()
    {
        var job = CreateJob();
        job.Settings.ContextWindowTokens = 8192;
        var input = CreateInput() with
        {
            Evidence = Enumerable.Range(1, 4).Select(index => new AiAudienceEvidence
            {
                Id = "m" + index, Kind = "Metrics", Label = "摘要", Text = new string('证', 1500)
            }).ToArray()
        };
        var seen = new List<string>();
        var client = new AiTestChatClient((_, messages) =>
        {
            if (messages.Count == 2)
            {
                Assert.Equal(0, Handoff(messages)["nextEvidenceCursor"]!.GetValue<int>());
                return UseTool("read_audience_evidence", "{}", promptTokens: null);
            }
            var response = ToolResponse(messages);
            seen.AddRange(response["items"]!.AsArray().Select(item => item!["id"]!.GetValue<string>()));
            return response["nextCursor"] is null
                ? UseTool("finish_audience_section", """{"overview":"已检查分片。","limitations":["无法据此得出偏好。"]}""")
                : UseTool("read_audience_evidence", "{}", promptTokens: null);
        });

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", new AiTestCheckpoint(), default);

        Assert.Equal("Completed", job.State);
        Assert.Equal(new[] { "m1", "m2", "m3", "m4" }, seen);
        Assert.True(job.Context.ContextCompactions > 0);
    }

    [Theory]
    [InlineData("AI_OUTPUT_LIMIT_REACHED", 4, "Failed")]
    [InlineData("AI_REQUEST_UNKNOWN", 1, "Interrupted")]
    [InlineData("AI_REQUEST_TIMEOUT", 1, "Interrupted")]
    public async Task StopsWhenTheMinimumTurnIsTruncatedOrTheOutcomeIsUnknown(string errorCode, int calls, string state)
    {
        var job = CreateJob();
        var client = new AiTestChatClient((_, _) => throw new AiProviderException(errorCode, true, 80, 2048));

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateInput(), "", new AiTestCheckpoint(), default);

        Assert.Equal(calls, client.Calls);
        Assert.Equal(state, job.State);
        Assert.Equal(errorCode, job.ErrorCode);
        Assert.False(job.RequestInFlight);
        Assert.Null(job.Result.AudiencePreferences);
    }

    [Fact]
    public async Task CanRetryAConnectionTimeoutWithoutEstimatingModelUsageForIt()
    {
        var job = CreateJob();
        var clock = new AiManualTimeProvider();
        var client = new AiTestChatClient((request, _) => request switch
        {
            1 => throw new AiProviderException("AI_CONNECT_TIMEOUT", retryable: true),
            2 => UseTool("read_audience_evidence", "{}"),
            3 => UseTool("finish_audience_section", """{"overview":"已检查时段。","limitations":["样本有限。"]}"""),
            _ => throw new InvalidOperationException("Unexpected model request.")
        });
        var running = new AiAudiencePreferencesRunner(client, clock).RunAsync(job, CreateInput(), "", new AiTestCheckpoint(), default);
        Assert.Equal(1, client.Calls);

        clock.Advance(TimeSpan.FromSeconds(1));
        await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Completed", job.State);
        Assert.Equal(3, client.Calls);
        Assert.Equal(1, job.RequestRetries);
        Assert.Equal(0, job.EstimatedTokens);
        Assert.Equal(40, job.CompletionTokens);
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("Failed")]
    [InlineData("Interrupted")]
    public async Task RestoresATerminalCheckpointWithoutMakingAnotherRequest(string phase)
    {
        var job = CreateJob();
        job.Context.Phase = phase;
        job.ErrorCode = phase == "Completed" ? null : "AI_OUTPUT_LIMIT_REACHED";
        if (phase == "Completed")
        {
            job.Result.IsComplete = true;
            job.Result.AudiencePreferences = new() { Overview = "已检查时段。", Limitations = ["样本有限。"] };
        }
        var client = new AiTestChatClient((_, _) => throw new InvalidOperationException("A terminal checkpoint must only be reported."));

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateInput(), "", new AiTestCheckpoint(), default);

        Assert.Equal(phase, job.State);
        Assert.Equal(0, client.Calls);
    }

    private static AiAnalysisJob CreateJob() => new()
    {
        Id = "section", SessionId = "report", Purpose = AiJobPurposes.AUDIENCE_PREFERENCES, State = "Running",
        Settings = new() { Model = "model", MaxOutputTokens = 2048 }
    };

    private static AiAudiencePreferencesInput CreateInput() => new()
    {
        Section = "Time", Evidence = [new() { Id = "m1", Kind = "Metrics", Label = "午间", Text = "午间有 30 次互动" }]
    };

    private static AiAudiencePreferencesInput CreateArchiveInput(int sources = 1) => CreateInput() with
    {
        Section = "Topic",
        ArchiveSources = Enumerable.Range(1, sources).Select(index => new AiAudienceArchiveSource
        {
            Id = "source" + index, Room = "直播间 " + index, StartedAtUtc = DateTime.UnixEpoch, ToMs = 60_000
        }).ToArray()
    };

    private static AiAudienceEvidence ArchiveEvidence(string id, string kind, string sourceId, string text) => new()
    {
        Id = id, Kind = kind, Label = "归档样本", Text = text, SourceId = sourceId, OffsetMs = 2000
    };

    private static AiCompletion ReadArchive(string sourceId, string kind, int? cursor = null, int limit = 4) =>
        UseTool("read_audience_archive", new JsonObject
        {
            ["sourceId"] = sourceId, ["kind"] = kind, ["fromMs"] = 1000, ["toMs"] = 5000,
            ["cursor"] = cursor, ["limit"] = limit
        }.ToJsonString());

    private static AiCompletion SubmitTopic(params string[] evidenceIds) =>
        UseTool("submit_audience_finding", new JsonObject
        {
            ["summary"] = "样本提到了晚间活动",
            ["evidenceIds"] = new JsonArray(evidenceIds.Select(id => JsonValue.Create(id)).ToArray())
        }.ToJsonString());

    private static JsonNode Handoff(JsonArray messages) => JsonNode.Parse(messages[1]!["content"]!.GetValue<string>())!;

    private static JsonNode ToolResponse(JsonArray messages) => JsonNode.Parse(messages[^1]!["content"]!.GetValue<string>())!;

    private static AiCompletion UseTool(string name, string arguments, long? promptTokens = 80) => new()
    {
        PromptTokens = promptTokens, CompletionTokens = 20, Message = new JsonObject
        {
            ["role"] = "assistant",
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "call", ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments }
            })
        }
    };
}
