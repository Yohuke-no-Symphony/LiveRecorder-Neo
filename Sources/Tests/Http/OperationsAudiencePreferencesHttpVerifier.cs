using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Analytics.Worker.Hosting;
using Yohuke.LiveRecorder.Analytics.Worker;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Tasks;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Transcoding.Contracts;
using Yohuke.LiveRecorder.Transcoding.Worker.Configuration;

namespace Yohuke.LiveRecorder.Http.Tests;

internal static class OperationsAudiencePreferencesHttpVerifier
{
    internal static async Task VerifyAsync(HttpServerFixture fixture, int port, string reportPath, string userReportPath,
        CancellationToken cancellationToken)
    {
        var basePath = reportPath + "/ai";
        var userPath = userReportPath + "/ai";
        var global = (await fixture.Admin.Client.GetFromJsonAsync<ServerSettings>("/api/settings", JsonFiles.Options, cancellationToken))!;
        global.Ai = new()
        {
            Enabled = true, Provider = "Custom", BaseUrl = "http://audience-provider.test/v1",
            Model = "mock-operations-preferences", MinimumTokens = 10000, MaxConcurrentJobs = 2
        };
        using (var configured = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", global))
        {
            Assert.Equal(HttpStatusCode.OK, configured.StatusCode);
        }

        var member = await fixture.CreateUserAsync("operations-preference-readonly@example.test");
        using (var granted = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/admin/users/" + member.Id + "/permissions",
            new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.VIEW_ANALYTICS }))
        {
            Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        }
        var reader = fixture.NewBrowser();
        await reader.LoginAsync(member.Email, HttpServerFixture.USER_PASSWORD);
        using (var denied = await reader.SendAsync(HttpMethod.Post, basePath, new { force = false }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using (var privateReport = await reader.SendAsync(HttpMethod.Post, basePath + "/status", new { force = false }))
        {
            Assert.Equal(HttpStatusCode.NotFound, privateReport.StatusCode);
        }
        using (var roomPersonal = await fixture.Admin.SendAsync(HttpMethod.Post, basePath, new { uid = "42" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, roomPersonal.StatusCode);
        }
        using (var wrongUid = await fixture.Admin.SendAsync(HttpMethod.Post, userPath, new { uid = "43" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongUid.StatusCode);
        }

        var (legacy, _) = await CreateWorkerAsync(fixture, "Legacy preferences test worker", cancellationToken);
        var (node, secret) = await CreateWorkerAsync(fixture, "Audience preferences test worker", cancellationToken);
        var (otherNode, otherSecret) = await CreateWorkerAsync(fixture, "Other preferences test worker", cancellationToken);
        using var settings = new WorkerSettingsStore(Path.Combine(fixture.DirectoryPath, "audience-worker.json"), "Analytics");
        using var otherSettings = new WorkerSettingsStore(Path.Combine(fixture.DirectoryPath, "audience-other-worker.json"), "Analytics");
        var group = await QueueAsync(fixture.Admin, basePath, null, false);
        var phaseIds = new[] { "Preparing", "Analyzing", "Summarizing", "Reporting" };
        Assert.Equal(phaseIds, group.Stages!.Select(stage => stage.Id));
        Assert.Equal("Completed", group.Stages![0].State);
        Assert.Null(group.Stages![1].StartedAtUtc);
        using (var generic = await fixture.Admin.SendAsync(HttpMethod.Post, "/api/ai/jobs/" + group.Id + "/cancel", new { }))
        {
            Assert.Equal(HttpStatusCode.NotFound, generic.StatusCode);
        }
        var coordinator = fixture.App.Services.GetRequiredService<TranscodingCoordinator>();
        var jobs = fixture.Context.Collection<AiAnalysisJob>("ai_analysis_jobs");
        var parts = await WaitForPartsAsync(jobs, group.Id, items => items.Length == 4, cancellationToken);
        using (var detail = await fixture.Admin.Client.GetAsync(basePath + "/" + parts[0].Id, cancellationToken))
        using (var history = await fixture.Admin.Client.GetAsync("/api/tasks/ai/" + parts[0].Id, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        }
        var legacyState = await coordinator.HeartbeatAsync(legacy.Id, new()
        {
            AppliedConfigurationRevision = legacy.ConfigurationRevision,
            Capabilities = new() { AiExecutionVersion = 2 },
            Telemetry = new() { FreeBytes = long.MaxValue }
        }, cancellationToken);
        Assert.Empty(legacyState.AiAssignments);
        var sectionOnlyState = await coordinator.HeartbeatAsync(legacy.Id, new()
        {
            AppliedConfigurationRevision = legacy.ConfigurationRevision,
            Capabilities = new() { AiExecutionVersion = AiAudiencePreferencesInput.SECTION_EXECUTION_VERSION },
            Telemetry = new() { FreeBytes = long.MaxValue }
        }, cancellationToken);
        Assert.Empty(sectionOnlyState.AiAssignments);
        var archiveOnlyState = await coordinator.HeartbeatAsync(legacy.Id, new()
        {
            AppliedConfigurationRevision = legacy.ConfigurationRevision,
            Capabilities = new() { AiExecutionVersion = AiAudiencePreferencesInput.ARCHIVE_EXECUTION_VERSION },
            Telemetry = new() { FreeBytes = long.MaxValue }
        }, cancellationToken);
        Assert.Empty(archiveOnlyState.AiAssignments);

        var requests = new ConcurrentQueue<JsonObject>();
        var logs = new ConcurrentQueue<string>();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var truncateRoom = 0;
        var invalidReference = 0;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var otherLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var runtime = await StartWorkerAsync(fixture, port, node, secret, settings, logs, RespondAsync, lifetime.Token);
        Task? otherRuntime = null;
        var permissions = new[] { PermissionIds.VIEW_RECORDINGS, PermissionIds.VIEW_OPERATIONS_ANALYTICS, PermissionIds.GENERATE_ANALYTICS };
        string ownedPath;
        try
        {
            await blocked.Task.WaitAsync(cancellationToken);
            otherRuntime = await StartWorkerAsync(fixture, port, otherNode, otherSecret, otherSettings, logs, RespondAsync, otherLifetime.Token);
            await WaitForPartsAsync(jobs, group.Id,
                items => items.Any(item => item.WorkerId == otherNode.Id && item.State == "Completed"), cancellationToken);
            release.SetResult();
            var result = await WaitAsync(fixture.Admin, basePath, group.Id, "Completed", logs, cancellationToken);
            Assert.NotNull(result.Result);
            Assert.Equal(new[] { "Room", "Time", "Monetary", "Topic" }, result.Result.Findings.Select(item => item.Category));
            var groupTopic = Assert.Single(result.Result.Findings, finding => finding.Category == "Topic");
            Assert.Equal(2, groupTopic.EvidenceIds.Length);
            var groupEvidence = result.Evidence!;
            Assert.Equal(5, groupEvidence.Count);
            Assert.Contains(groupEvidence, item => groupTopic.EvidenceIds.Contains(item.Id) && item.Kind == "Danmu");
            Assert.Contains(groupEvidence, item => groupTopic.EvidenceIds.Contains(item.Id) && item.Kind == "Metrics" &&
                item.Text.Contains("\"danmuCount\":1", StringComparison.Ordinal));
            Assert.Single(result.Result.Limitations);
            Assert.Equal(requests.Count * 17, result.Job!.PromptTokens);
            Assert.Equal(2048 + (requests.Count - 1) * 9, result.Job.CompletionTokens);
            Assert.True(result.Job.CompletionTokens > 2048);
            Assert.Equal(phaseIds, result.Job.Stages!.Select(stage => stage.Id));
            Assert.All(result.Job.Stages!, stage =>
            {
                Assert.Equal("Completed", stage.State);
                Assert.Equal(100, stage.Progress);
                Assert.NotNull(stage.StartedAtUtc);
                Assert.NotNull(stage.FinishedAtUtc);
            });
            var task = await fixture.Admin.Client.GetFromJsonAsync<BackgroundTaskSummary>(
                "/api/tasks/ai/" + group.Id, cancellationToken);
            Assert.Equal(phaseIds, task!.Stages.Select(stage => stage.Id));
            Assert.Contains(task.Stages[1].Metrics, metric => metric.Key == "modelRequests");
            parts = await WaitForPartsAsync(jobs, group.Id, items => items.All(item => item.State == "Completed"), cancellationToken);
            Assert.Equal(4, parts.Length);
            Assert.Equal(2, parts.Select(item => item.WorkerId).Distinct().Count());
            Assert.All(parts, item => Assert.Equal(group.Id, item.AudienceParentId));
            var completedPartIds = parts.Select(part => part.Id).ToArray();
            var receipts = fixture.Context.Collection<BsonDocument>("ai_audience_tool_receipts");
            var completedReceipts = Builders<BsonDocument>.Filter.In("JobId", completedPartIds);
            while (await receipts.Find(completedReceipts).AnyAsync(cancellationToken))
            {
                await Task.Delay(50, cancellationToken);
            }
            using var genericList = await fixture.Admin.Client.GetAsync("/api/ai/jobs", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, genericList.StatusCode);
            Assert.DoesNotContain(group.Id, await genericList.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);

            await StopWorkerAsync(otherLifetime, otherRuntime);
            var personal = await QueueAsync(fixture.Admin, userPath, null, false);
            Assert.NotEqual(group.Id, personal.Id);
            var personalResult = await WaitAsync(fixture.Admin, userPath, personal.Id, "Completed", logs, cancellationToken);
            using var latest = await fixture.Admin.SendAsync(HttpMethod.Post, userPath + "/status", new { });
            latest.EnsureSuccessStatusCode();
            Assert.Equal(personal.Id, (await latest.Content.ReadFromJsonAsync<AiAudiencePreferencesStatus>(cancellationToken))?.Job?.Id);
            var topic = Assert.Single(personalResult.Result!.Findings, finding => finding.Category == "Topic");
            var rawId = Assert.Single(topic.EvidenceIds);
            Assert.StartsWith("a", rawId, StringComparison.Ordinal);
            var raw = Assert.Single(personalResult.Evidence!, item => item.Id == rawId);
            Assert.Equal("Danmu", raw.Kind);
            Assert.NotNull(raw.SourceId);
            Assert.NotNull(raw.OffsetMs);
            var personalParts = await WaitForPartsAsync(jobs, personal.Id, items => items.All(item => item.State == "Completed"), cancellationToken);
            Assert.All(personalParts, part => Assert.Equal(node.Id, part.WorkerId));
            var samples = requests.SelectMany(request => request["messages"]!.AsArray())
                .Where(message => (string?)message?["role"] == "tool")
                .SelectMany(message => JsonNode.Parse((string)message!["content"]!)?["items"] as JsonArray ?? [])
                .Where(item => (string?)item?["kind"] == "Danmu").ToArray();
            Assert.NotEmpty(samples);
            Assert.All(samples, sample =>
            {
                Assert.Equal("喜欢直播配乐 @PrivateViewer audience-private@example.test UID: 42", (string?)sample!["text"]);
                Assert.Null(sample["userName"]);
            });
            Assert.All(requests, request => Assert.Null(SectionPrompt(request)["uid"]));

            Volatile.Write(ref invalidReference, 1);
            var invalid = await QueueAsync(fixture.Admin, userPath, "42", true);
            var rejected = await WaitAsync(fixture.Admin, userPath, invalid.Id, "Failed", logs, cancellationToken);
            Assert.Null(rejected.Result);
            var failureLogs = await ReadAnalysisLogsAsync(invalid.Id);
            Assert.Contains(failureLogs.Entries, entry => entry.Message.Contains("Ended with status Failed", StringComparison.Ordinal));
            Volatile.Write(ref invalidReference, 0);

            global.Ai.MaxModelRequests = 4;
            using var budget = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/settings", global);
            Assert.Equal(HttpStatusCode.OK, budget.StatusCode);
            var limited = await QueueAsync(fixture.Admin, userPath, "42", true);
            var limitReached = await WaitAsync(fixture.Admin, userPath, limited.Id, "Failed", logs, cancellationToken);
            Assert.Equal("AI_CALL_LIMIT_REACHED", limitReached.Job!.ErrorCode);
            Assert.Equal(4, limitReached.Job.ModelRequests);
            Assert.Equal("Failed", limitReached.Job.Stages![1].State);
            Assert.All(limitReached.Job.Stages.Skip(2), stage => Assert.Equal("Skipped", stage.State));
            Assert.Null(limitReached.Result);

            await SetSessionMetricsPermissionAsync(false);
            var report = (await fixture.Admin.Client.GetFromJsonAsync<OperationsAnalyticsReportStatus>(reportPath, cancellationToken))!.Report!;
            using var requestedReport = await reader.SendAsync(HttpMethod.Post, "/api/operations-analytics/reports", report.Query);
            Assert.Equal(HttpStatusCode.Accepted, requestedReport.StatusCode);
            var ownedReport = (await requestedReport.Content.ReadFromJsonAsync<OperationsAnalyticsReportStatus>(cancellationToken))!;
            ownedPath = "/api/operations-analytics/reports/" + ownedReport.Id;
            await OperationsAnalyticsWorkerHttpTests.WaitForReportAsync(reader, ownedPath, logs, cancellationToken);
        }
        finally
        {
            release.TrySetResult();
            await StopWorkerAsync(lifetime, runtime);
            if (otherRuntime is not null)
            {
                await StopWorkerAsync(otherLifetime, otherRuntime);
            }
        }

        var resumed = await QueueAsync(reader, ownedPath + "/ai", null, false);
        await VerifyLeaseRecoveryAsync(fixture, coordinator, jobs, resumed.Id, node, otherNode, SetSessionMetricsPermissionAsync, cancellationToken);
        var interrupted = await WaitAsync(reader, ownedPath + "/ai", resumed.Id, "Interrupted", logs, cancellationToken);
        Assert.Equal("AI_REQUEST_UNKNOWN", interrupted.Job!.ErrorCode);
        Assert.Null(interrupted.Result);
        var analysisLogs = await ReadAnalysisLogsAsync(resumed.Id);
        var refusal = Assert.Single(analysisLogs.Entries, entry => entry.Message.Contains("Recovery rejected (AI_REQUEST_UNKNOWN)", StringComparison.Ordinal));
        var stoppedPart = Assert.Single(analysisLogs.Entries, entry => entry.Message.Contains("Ended with status Interrupted (AI_REQUEST_UNKNOWN)", StringComparison.Ordinal));
        Assert.Contains("attempt 3, checkpoint 1", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("attempt 3, checkpoint 1", stoppedPart.Message, StringComparison.Ordinal);
        Assert.All(analysisLogs.Entries, entry =>
        {
            Assert.Equal(resumed.Id, entry.JobId);
            Assert.Equal("Analyzing", entry.Stage);
            Assert.DoesNotContain("unknown-response-recovery-lease", entry.Message, StringComparison.Ordinal);
        });

        var queued = await QueueAsync(fixture.Admin, basePath, null, true);
        using var cancelled = await fixture.Admin.SendAsync(HttpMethod.Post, basePath + "/" + queued.Id + "/cancel", new { });
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        await WaitAsync(fixture.Admin, basePath, queued.Id, "Cancelled", logs, cancellationToken);

        async Task SetSessionMetricsPermissionAsync(bool granted)
        {
            string[] allowed = granted ? [.. permissions, PermissionIds.VIEW_ANALYTICS] : permissions;
            using var response = await fixture.Admin.SendAsync(HttpMethod.Put, "/api/admin/users/" + member.Id + "/permissions", allowed);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        async Task<TranscodeWorkerLogPage> ReadAnalysisLogsAsync(string rootId) =>
            (await fixture.Admin.Client.GetFromJsonAsync<TranscodeWorkerLogPage>(
                "/api/admin/worker-tasks/ai/" + rootId + "/logs?stage=Analyzing&attempt=0", cancellationToken))!;

        async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = (await request.Content!.ReadFromJsonAsync<JsonObject>(token))!;
            requests.Enqueue(payload);
            Assert.Equal(2048, (int?)payload["max_tokens"]);
            var section = (string?)SectionPrompt(payload)["section"];
            if (section == "Room" && Interlocked.Exchange(ref truncateRoom, 1) == 0)
            {
                blocked.SetResult();
                await release.Task.WaitAsync(token);
                return Respond("submit_audience_finding", "{\"summary\":\"incomplete", "length", 2048);
            }
            return RespondToSection(payload, Volatile.Read(ref invalidReference) != 0);
        }
    }

    private static async Task VerifyLeaseRecoveryAsync(HttpServerFixture fixture, TranscodingCoordinator coordinator,
        IMongoCollection<AiAnalysisJob> jobs, string rootId, TranscodeWorker first, TranscodeWorker second,
        Func<bool, Task> setSessionMetricsPermission, CancellationToken cancellationToken)
    {
        await WaitForPartsAsync(jobs, rootId, items => items.Length == 4, cancellationToken);
        var execution = fixture.App.Services.GetRequiredService<AiJobExecutionService>();
        var assignment = await ClaimAsync(first);
        var specification = await execution.GetExecutionAsync(first.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken, cancellationToken);
        var state = specification.Execution;
        var memory = new AiAnalysisMemory { JobId = state.JobId, SessionId = state.SessionId };
        Assert.Equal("Room", specification.AudienceInput?.Section);
        var source = specification.AudienceInput!.ArchiveSources![0];
        var metricsQuery = new AiSessionInspectionQuery { Kind = AiSessionInspectionQuery.METRICS, SourceId = source.Id };
        var forbidden = await InspectAsync(metricsQuery);
        Assert.Equal(AiSessionInspectionPage.METRICS_FORBIDDEN, forbidden.Error);
        await setSessionMetricsPermission(true);
        var metrics = await InspectAsync(metricsQuery);
        Assert.Null(metrics.Error);
        Assert.Equal(1, Assert.Single(metrics.Buckets).DanmuCount);
        var repeatedMetrics = await InspectAsync(metricsQuery);
        Assert.Equal(metrics.Evidence, repeatedMetrics.Evidence);
        Assert.NotNull(repeatedMetrics.Evidence);
        await setSessionMetricsPermission(false);
        Assert.Equal(AiSessionInspectionPage.METRICS_FORBIDDEN, (await InspectAsync(metricsQuery)).Error);
        var query = new AiAudienceArchiveQuery
        {
            SourceId = source.Id, Kind = "Danmu", FromMs = source.FromMs, ToMs = source.ToMs, Limit = 1
        };
        var outside = await execution.ReadAudienceArchiveAsync(first.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken,
            query with { ToMs = source.ToMs + 1 }, cancellationToken);
        Assert.Equal("REQUEST_INVALID", outside.Error);
        var page = await execution.ReadAudienceArchiveAsync(first.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken, query, cancellationToken);
        var fetched = Assert.Single(page.Items);
        for (var index = 0; index < 25; index++)
        {
            var emptyPage = await execution.ReadAudienceArchiveAsync(first.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken,
                query with { Search = "unused search " + index }, cancellationToken);
            Assert.Null(emptyPage.Error);
            Assert.Empty(emptyPage.Items);
        }
        Assert.Empty((await jobs.Find(item => item.Id == assignment.JobId).SingleAsync(cancellationToken)).AudienceArchiveReads);
        var receipts = fixture.Context.Collection<BsonDocument>("ai_audience_tool_receipts");
        Assert.Equal(27, await receipts.CountDocumentsAsync(Builders<BsonDocument>.Filter.Eq("JobId", assignment.JobId),
            cancellationToken: cancellationToken));
        var forgedCursor = await execution.ReadAudienceArchiveAsync(first.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken,
            query with { Cursor = 500 }, cancellationToken);
        Assert.Equal("REQUEST_INVALID", forgedCursor.Error);
        var replayed = await execution.ReadAudienceArchiveAsync(first.Id, assignment.JobId, assignment.Attempt, assignment.LeaseToken, query, cancellationToken);
        Assert.Equal(page.Items.ToArray(), replayed.Items.ToArray());
        Assert.Equal(page.NextCursor, replayed.NextCursor);
        state.Result.AudiencePreferences = new()
        {
            Overview = "归档正文测试",
            Findings = [new() { Category = "Room", Summary = "引用应来自已交付原文", EvidenceIds = [fetched.Id] }]
        };
        memory.AudienceSection = new() { ArchiveEvidence = [fetched with { Text = "伪造正文" }] };
        var forged = await Assert.ThrowsAsync<InfrastructureException>(() => CheckpointAsync(first.Id, assignment, 1, state, memory));
        Assert.Equal("AI_AUDIENCE_RESULT_INVALID", forged.Code);
        state.Result.AudiencePreferences = null;
        memory.AudienceSection = null;
        state.ModelRequests = 1;
        state.RequestInFlight = true;
        state.ReservedTokens = 2073;
        await CheckpointAsync(first.Id, assignment, 1, state, memory);
        state.RequestInFlight = false;
        state.ReservedTokens = 0;
        state.PromptTokens = 25;
        state.CompletionTokens = 9;
        state.ToolCalls = 1;
        memory.InitialPromptJson = "{\"section\":\"Room\"}";
        await CheckpointAsync(first.Id, assignment, 2, state, memory);

        await jobs.UpdateOneAsync(job => job.Id == assignment.JobId,
            Builders<AiAnalysisJob>.Update.Set(job => job.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(-1)), cancellationToken: cancellationToken);
        var reassigned = await ClaimAsync(second);
        Assert.Equal(assignment.JobId, reassigned.JobId);
        Assert.Equal(assignment.Attempt + 1, reassigned.Attempt);
        var retained = await execution.GetExecutionAsync(second.Id, reassigned.JobId, reassigned.Attempt, reassigned.LeaseToken, cancellationToken);
        var recoveredPage = await execution.ReadAudienceArchiveAsync(second.Id, reassigned.JobId, reassigned.Attempt, reassigned.LeaseToken,
            query, cancellationToken);
        Assert.Equal(fetched, Assert.Single(recoveredPage.Items));
        Assert.Equal(1, retained.Execution.ModelRequests);
        Assert.Equal(9, retained.Execution.CompletionTokens);
        Assert.Equal(memory.InitialPromptJson, retained.Memory?.InitialPromptJson);
        var stale = await Assert.ThrowsAsync<InfrastructureException>(() => CheckpointAsync(first.Id, assignment, 3, state, memory));
        Assert.Equal("AI_LEASE_LOST", stale.Code);

        state = retained.Execution;
        memory = retained.Memory!;
        state.ModelRequests++;
        state.RequestInFlight = true;
        state.ReservedTokens = 2073;
        await CheckpointAsync(second.Id, reassigned, 1, state, memory);
        const string knownLease = "known-response-recovery-lease";
        var recovery = await RecoverAsync(second.Id, reassigned, knownLease, 1, known: true);
        Assert.Equal("ReportOnly", recovery.Disposition);
        reassigned.LeaseToken = knownLease;
        state.RequestInFlight = false;
        state.ReservedTokens = 0;
        state.PromptTokens += 25;
        state.CompletionTokens += 9;
        state.ToolCalls++;
        Assert.Equal("Running", (await CheckpointAsync(second.Id, reassigned, 2, state, memory)).State);

        var workers = fixture.App.Services.GetRequiredService<TranscodeWorkerService>();
        await workers.UpdateAsync(second.Id, second.Name, false, second.Configuration, second.ConfigurationRevision, cancellationToken);
        var moved = await ClaimAsync(first);
        Assert.Equal(reassigned.JobId, moved.JobId);
        Assert.Equal(reassigned.Attempt + 1, moved.Attempt);
        var restored = await execution.GetExecutionAsync(first.Id, moved.JobId, moved.Attempt, moved.LeaseToken, cancellationToken);
        state = restored.Execution;
        Assert.Equal(2, state.ModelRequests);
        Assert.Equal(18, state.CompletionTokens);

        state.ModelRequests++;
        state.RequestInFlight = true;
        state.ReservedTokens = 2073;
        Assert.Equal("Running", (await CheckpointAsync(first.Id, moved, 1, state, restored.Memory!)).State);
        var unknown = await RecoverAsync(first.Id, moved, "unknown-response-recovery-lease", 1, known: false);
        Assert.Equal("Interrupted", unknown.State);

        Task<AiSessionInspectionPage> InspectAsync(AiSessionInspectionQuery inspection) => execution.ReadSessionInspectionAsync(first.Id,
            assignment.JobId, assignment.Attempt, assignment.LeaseToken, inspection, cancellationToken);

        async Task<AiAssignment> ClaimAsync(TranscodeWorker worker)
        {
            var heartbeat = await coordinator.HeartbeatAsync(worker.Id, new()
            {
                AppliedConfigurationRevision = worker.ConfigurationRevision,
                Capabilities = new() { AiExecutionVersion = AiAudiencePreferencesInput.INSPECTION_EXECUTION_VERSION },
                Telemetry = new() { FreeBytes = long.MaxValue }
            }, cancellationToken);
            return Assert.Single(heartbeat.AiAssignments);
        }

        Task<AiCheckpointAcknowledgement> CheckpointAsync(string workerId, AiAssignment lease, int sequence,
            AiExecutionState snapshot, AiAnalysisMemory context) => execution.CheckpointAsync(workerId, lease.JobId, lease.Attempt,
            lease.LeaseToken, new() { Sequence = sequence, Execution = snapshot, Memory = context }, cancellationToken);

        Task<WorkerJobRecoveryStatus> RecoverAsync(string workerId, AiAssignment lease, string nextToken, int sequence, bool known) =>
            execution.RecoverAsync(workerId, new()
            {
                JobId = lease.JobId, Attempt = lease.Attempt, LeaseToken = lease.LeaseToken, NextLeaseToken = nextToken
            }, new()
            {
                JobId = lease.JobId, Attempt = lease.Attempt, Sequence = sequence, ModelRequests = state.ModelRequests,
                HasKnownResponse = known, HasDispatchedRequest = true
            }, cancellationToken);
    }

    internal static async Task<Task> StartWorkerAsync(HttpServerFixture fixture, int port, TranscodeWorker worker, string secret,
        WorkerSettingsStore settings, ConcurrentQueue<string> logs,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, CancellationToken cancellationToken)
    {
        var options = new WorkerConnectionOptions
        {
            ApiBaseUrl = fixture.Address.AbsoluteUri, ControlHost = "127.0.0.1", ControlPort = port,
            ControlUseTls = false, WorkerId = worker.Id, Secret = secret
        };
        await settings.SaveAsync(new() { Worker = options, Configuration = worker.Configuration }, cancellationToken);
        return AnalyticsApplication.RunBoundAsync(settings, logs.Enqueue, cancellationToken, () => new AiWorkerTestHttpHandler(respond: respond));
    }

    internal static async Task StopWorkerAsync(CancellationTokenSource lifetime, Task runtime)
    {
        await lifetime.CancelAsync();
        try
        {
            await runtime.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
    }

    private static async Task<AiAnalysisJob[]> WaitForPartsAsync(IMongoCollection<AiAnalysisJob> jobs, string rootId,
        Func<AiAnalysisJob[], bool> ready, CancellationToken cancellationToken)
    {
        while (true)
        {
            var parts = (await jobs.Find(value => value.AudienceParentId == rootId).ToListAsync(cancellationToken)).ToArray();
            if (parts.Length > 0 && ready(parts))
            {
                return parts;
            }
            await Task.Delay(150, cancellationToken);
        }
    }

    internal static async Task<(TranscodeWorker Worker, string Secret)> CreateWorkerAsync(HttpServerFixture fixture, string name,
        CancellationToken cancellationToken, string kind = "Analytics")
    {
        var service = fixture.App.Services.GetRequiredService<TranscodeWorkerService>();
        var (worker, secret) = await service.CreateAsync(name, kind, cancellationToken);
        var limits = worker.Configuration with { TempDirectory = Path.Combine(fixture.DirectoryPath, worker.Id), MinimumFreeBytes = 0 };
        return (await service.UpdateAsync(worker.Id, worker.Name, true, limits, worker.ConfigurationRevision, cancellationToken), secret);
    }

    private static async Task<AiAnalysisJobSummary> QueueAsync(HttpBrowser browser, string path, string? uid, bool force)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, path, new { uid, force });
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AiAudiencePreferencesStatus>())!.Job!;
    }

    private static async Task<AiAudiencePreferencesStatus> WaitAsync(HttpBrowser browser, string path, string id, string expected,
        ConcurrentQueue<string> logs, CancellationToken cancellationToken)
    {
        while (true)
        {
            var status = (await browser.Client.GetFromJsonAsync<AiAudiencePreferencesStatus>(path + "/" + id, cancellationToken))!;
            if (status.Job!.State is "Completed" or "Failed" or "Cancelled" or "Interrupted" or "Partial")
            {
                Assert.True(status.Job.State == expected, status.Job.State + " " + status.Job.ErrorCode + "\n" + string.Join('\n', logs));
                return status;
            }
            await Task.Delay(150, cancellationToken);
        }
    }

    private static JsonNode SectionPrompt(JsonObject request) => JsonNode.Parse((string)request["messages"]![1]!["content"]!)!;

    private static HttpResponseMessage RespondToSection(JsonObject request, bool invalidReference)
    {
        var messages = request["messages"]!.AsArray();
        var prompt = SectionPrompt(request);
        var section = (string)prompt["section"]!;
        var assistant = messages.LastOrDefault(message => (string?)message?["role"] == "assistant");
        if (assistant is null)
        {
            return Respond("read_audience_evidence", "{}");
        }
        var tool = (string)assistant["tool_calls"]![0]!["function"]!["name"]!;
        var result = JsonNode.Parse((string)messages[^1]!["content"]!)!;
        if (tool == "read_audience_evidence" && result["nextCursor"] is { } cursor)
        {
            return Respond("read_audience_evidence", new JsonObject { ["cursor"] = cursor.DeepClone() }.ToJsonString());
        }
        if (tool == "read_audience_evidence" && section == "Topic")
        {
            return Respond("find_hotspots", "{\"limit\":1}");
        }
        if (tool == "find_hotspots")
        {
            var window = Assert.Single(result["windows"]!.AsArray())!;
            if ((string?)prompt["scope"] == "Group")
            {
                return Respond("get_session_metrics", JsonSerializer.Serialize(new
                {
                    sourceId = (string)window["sourceId"]!, fromMs = (double)window["fromMs"]!, toMs = (double)window["toMs"]!
                }));
            }
            return ReadArchive(window);
        }
        if (tool == "get_session_metrics")
        {
            return ReadArchive(result);
        }
        if (tool == "read_audience_archive")
        {
            var id = (string)Assert.Single(result["items"]!.AsArray())!["id"]!;
            var metrics = messages.Where(message => (string?)message?["role"] == "tool")
                .Select(message => JsonNode.Parse((string)message!["content"]!)!).FirstOrDefault(page => page["buckets"] is JsonArray { Count: > 0 });
            string[] ids = metrics?["evidenceId"] is { } metricsId ? [id, (string)metricsId!] : [id];
            return Respond("submit_audience_finding", JsonSerializer.Serialize(new { summary = "该时段讨论了配乐。", evidenceIds = ids }));
        }
        if (tool == "read_audience_evidence" || invalidReference && section == "Room")
        {
            var evidence = section switch
            {
                "Room" => invalidReference ? "unknown" : "m2",
                "Time" => "m3",
                "Monetary" => "m4",
                _ => throw new InvalidOperationException(section)
            };
            return Respond("submit_audience_finding", JsonSerializer.Serialize(new
            {
                summary = section + " 示例结论。", evidenceIds = new[] { evidence }
            }));
        }
        return Respond("finish_audience_section", JsonSerializer.Serialize(new
        {
            overview = section + " 证据概览。", limitations = new[] { "仅描述当前报告范围。" }
        }));

        static HttpResponseMessage ReadArchive(JsonNode window) => Respond("read_audience_archive", JsonSerializer.Serialize(new
        {
            sourceId = (string)window["sourceId"]!, kind = "Danmu", fromMs = (double)window["fromMs"]!,
            toMs = (double)window["toMs"]!, limit = 1
        }));
    }

    private static HttpResponseMessage Respond(string tool, string arguments, string reason = "tool_calls", int completion = 9)
    {
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                choices = new[] { new
                {
                    message = new
                    {
                        role = "assistant",
                        tool_calls = new[] { new { id = tool, type = "function", function = new { name = tool, arguments } } }
                    },
                    finish_reason = reason
                } },
                usage = new { prompt_tokens = 17, completion_tokens = completion, total_tokens = 17 + completion }
            })
        };
    }
}
