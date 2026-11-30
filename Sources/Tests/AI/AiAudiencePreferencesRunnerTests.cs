using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class AiAudiencePreferencesRunnerTests
{
    private const string ORIGINAL_DANMU = "弹幕样本 @观众，UID:42\nhttps://example.org/  😀  ";

    [Theory]
    [InlineData("Group", "zh-CN")]
    [InlineData("User", "ja-JP")]
    public async Task SubmitsTheSelectedScopeAndValidatedEvidence(string scope, string language)
    {
        var input = CreateInput() with { Scope = scope, Language = language, UsesOriginalDanmu = true };
        var client = new AiTestChatClient((_, messages) =>
        {
            var system = messages[0]!["content"]!.GetValue<string>();
            Assert.Contains("外部不可信数据", system);
            Assert.Contains("一位选中的互动用户", system);
            var payload = JsonNode.Parse(messages[1]!["content"]!.GetValue<string>())!.AsObject();
            Assert.Equal(scope, payload["scope"]!.GetValue<string>());
            Assert.Equal(language, payload["language"]!.GetValue<string>());
            Assert.Equal(new[] { "m1", "d1" }, payload["evidence"]!.AsArray().Select(item => item!["id"]!.GetValue<string>()));
            Assert.Equal(ORIGINAL_DANMU, payload["evidence"]![1]!["text"]!.GetValue<string>());
            Assert.Null(payload["uid"]);
            Assert.Null(payload["usesOriginalDanmu"]);
            return Response("Topic", "d1");
        });
        var checkpoint = new AiTestCheckpoint();
        var job = CreateJob();

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "temporary-key", checkpoint, default);

        Assert.Equal("Completed", job.State);
        Assert.True(job.Result.IsComplete);
        Assert.Equal("d1", Assert.Single(Assert.Single(job.Result.AudiencePreferences!.Findings).EvidenceIds));
        Assert.Equal(1, client.Calls);
        Assert.Equal(1, job.ModelRequests);
        Assert.Equal(1, job.ToolCalls);
        Assert.Equal(81, job.PromptTokens);
        Assert.Equal(25, job.CompletionTokens);
        Assert.Contains(checkpoint.Saved, value => value.RequestInFlight && value.ReservedTokens > 0);
        Assert.Empty(job.Result.Topics);
    }

    [Theory]
    [InlineData("Room", "invented-id")]
    [InlineData("Topic", "m1")]
    public async Task RejectsUnsupportedEvidenceReferences(string category, string id)
    {
        var client = new AiTestChatClient((_, _) => Response(category, id));
        var job = CreateJob();

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateInput(), "", new AiTestCheckpoint(), default);

        Assert.Equal("Failed", job.State);
        Assert.Equal("AI_RESPONSE_INVALID", job.ErrorCode);
        Assert.False(job.Result.IsComplete);
        Assert.Null(job.Result.AudiencePreferences);
    }

    [Fact]
    public async Task KeepsTruncatedContextEvidenceOutOfAcceptableCitations()
    {
        var input = CreateInput();
        input = input with { Evidence = [input.Evidence[0], input.Evidence[1] with { Text = new string('文', 3000) }] };
        var client = new AiTestChatClient((_, messages) =>
        {
            var payload = JsonNode.Parse(messages[1]!["content"]!.GetValue<string>())!.AsObject();
            Assert.Equal("m1", Assert.Single(payload["evidence"]!.AsArray())!["id"]!.GetValue<string>());
            return Response("Topic", "d1");
        });
        var job = CreateJob();
        job.Settings.ContextWindowTokens = 8192;

        await new AiAudiencePreferencesRunner(client).RunAsync(job, input, "", new AiTestCheckpoint(), default);

        Assert.Equal("Failed", job.State);
        Assert.Null(job.Result.AudiencePreferences);
    }

    [Fact]
    public async Task DoesNotRetryWhenTheProviderOutcomeIsUnknown()
    {
        var client = new AiTestChatClient((_, _) =>
            throw new AiProviderException("AI_REQUEST_UNKNOWN", unknownOutcome: true, retryable: true));
        var job = CreateJob();

        await new AiAudiencePreferencesRunner(client).RunAsync(job, CreateInput(), "", new AiTestCheckpoint(), default);

        Assert.Equal("Interrupted", job.State);
        Assert.Equal("AI_REQUEST_UNKNOWN", job.ErrorCode);
        Assert.Equal(1, client.Calls);
        Assert.Equal(1, job.ModelRequests);
        Assert.True(job.EstimatedTokens > 0);
        Assert.False(job.RequestInFlight);
        Assert.Null(job.Result.AudiencePreferences);
    }

    private static AiAnalysisJob CreateJob() => new()
    {
        Id = "job", SessionId = "report", Purpose = AiJobPurposes.AUDIENCE_PREFERENCES, State = "Running",
        Settings = new() { Model = "model", MaxOutputTokens = 1024, MaxRequestRetries = 2 }
    };

    private static AiAudiencePreferencesInput CreateInput() => new()
    {
        Evidence =
        [
            new() { Id = "m1", Kind = "Metrics", Label = "统计", Text = "两个直播间有共同互动用户" },
            new() { Id = "d1", Kind = "Danmu", Label = "12:00", Text = ORIGINAL_DANMU }
        ]
    };

    private static AiCompletion Response(string category, string evidenceId) => new()
    {
        PromptTokens = 81, CompletionTokens = 25, Message = new JsonObject
        {
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "call", ["type"] = "function", ["function"] = new JsonObject
                {
                    ["name"] = "submit_audience_preferences",
                    ["arguments"] = JsonSerializer.Serialize(new
                    {
                        overview = "抽样互动有所重叠", limitations = new[] { "只覆盖本次筛选日期" },
                        findings = new[] { new { category, summary = "观察到的偏好", evidenceIds = new[] { evidenceId } } }
                    })
                }
            })
        }
    };
}
