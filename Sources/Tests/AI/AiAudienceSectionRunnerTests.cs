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
