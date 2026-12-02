using Yohuke.LiveRecorder.AI;
using System.Text.Json.Nodes;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Execution;
using Yohuke.LiveRecorder.Analytics.Worker.Storage;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Transcoding.Worker.Transport;

namespace Yohuke.LiveRecorder.Analytics.Worker.Tests;

public sealed class AiAudiencePreferencesRecoveryTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ai-audience-recovery-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task KnownPreferenceResponseCanBeRecoveredUnderAReportOnlyLease()
    {
        var input = new AiAudiencePreferencesInput
        {
            Scope = "User",
            Evidence = [new() { Id = "m1", Kind = "Metrics", Label = "午间时段", Text = "共 25 次互动" }]
        };
        var job = new AiAnalysisJob
        {
            Id = "job", SessionId = "report", Purpose = AiJobPurposes.AUDIENCE_PREFERENCES, State = "Running",
            Settings = new() { Model = "model", MaxModelRequests = 1, MaxToolCalls = 1 }
        };
        var store = new AiCheckpointStore(directory, new() { JobId = job.Id, Attempt = 1 });
        var lease = new AiExecutionLease();
        lease.Renew(90);
        var transfer = new AiTestTransport
        {
            OnCheckpoint = payload => payload.Execution.PromptTokens > 0 ? throw new WorkerLeaseLostException("Lost lease.") : Task.CompletedTask
        };
        var provider = new AiTestChatClient { Handler = () => Task.FromResult(Response()) };
        var checkpoint = new AiRemoteCheckpoint(store, lease, transfer);

        var runner = new AiAudiencePreferencesRunner(new JournaledAiChatClient(provider, store, lease));
        await Assert.ThrowsAsync<WorkerLeaseLostException>(() => runner.RunAsync(job, input, "provider-key", checkpoint, default));
        Assert.True(store.Read().Journal!.HasKnownResponse);
        Assert.False(store.Read().Journal!.Applied);

        var reopened = new AiCheckpointStore(directory, store.Read().Assignment);
        var reportingLease = new AiExecutionLease();
        reportingLease.Renew(90, true);
        var reportTransfer = new AiTestTransport();
        var recovery = new AiRemoteCheckpoint(reopened, reportingLease, reportTransfer);
        var recovered = recovery.PrepareRecovery(new() { Execution = store.Read().Journal!.BeforeExecution });
        var retryRunner = new AiAudiencePreferencesRunner(new JournaledAiChatClient(provider, reopened, reportingLease));
        await retryRunner.RunAsync(recovered, input, "provider-key", recovery, default);
        await recovery.CompleteAsync(recovered, null, default);

        Assert.Equal("Completed", recovered.State);
        Assert.Equal("Time", Assert.Single(recovered.Result.AudiencePreferences!.Findings).Category);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(1, recovered.ModelRequests);
        Assert.Equal(1, recovered.ToolCalls);
        Assert.Equal(75, recovered.PromptTokens);
        Assert.Equal(30, recovered.CompletionTokens);
        Assert.DoesNotContain(reportTransfer.Checkpoints, payload => payload.Execution.RequestInFlight);
        Assert.True(reopened.Read().Journal!.Applied);
        Assert.False(File.Exists(Path.Combine(directory, "evidence.jsonl")));
        Assert.DoesNotContain("provider-key", File.ReadAllText(reopened.Path));
    }

    private static AiCompletion Response() => new()
    {
        PromptTokens = 75, CompletionTokens = 30, Message = new JsonObject
        {
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "returned-call", ["type"] = "function", ["function"] = new JsonObject
                {
                    ["name"] = "submit_audience_preferences",
                    ["arguments"] = """
                        {"overview":"午间互动较集中","limitations":["时段推断仅依据统计"],"findings":[{"category":"Time","summary":"午间出现互动","evidenceIds":["m1"]}]}
                        """
                }
            })
        }
    };

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }
}
