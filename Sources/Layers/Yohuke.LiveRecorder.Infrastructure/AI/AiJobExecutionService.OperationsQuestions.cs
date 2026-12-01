using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

public sealed partial class AiJobExecutionService
{
    private const int MAX_OPERATIONS_EVIDENCE = 16;

    private static bool CanPauseQuestionTurn(AiAnalysisJob job) => job.Purpose == AiJobPurposes.OPERATIONS_QUESTION &&
        job is { RequestInFlight: false, UnsettledModelRequest: false, Context.Phase: "AwaitingReply" } &&
        job.Result.OperationsAnswer?.Clarification is { } clarification &&
        job.OperationsQuestion is { } input && input.Replies.All(reply => reply.ClarificationId != clarification.Id);

    private static void PauseQuestionTurn(AiAnalysisJob job)
    {
        job.State = "AwaitingReply";
        job.LeaseOwner = null;
        job.LeaseUntilUtc = null;
        job.FinishedAtUtc = null;
        job.ReportOnlyRecovery = false;
    }

    /// <summary>读取当前问答冻结报表的一页统计并保存其引用凭据。</summary>
    public async Task<OperationsQuestionToolPage> ReadOperationsStatisticsAsync(string workerId, string jobId, int attempt, string token,
        OperationsQuestionAnalyticsQuery query, CancellationToken cancellationToken)
    {
        var job = await RequireQuestionAsync(workerId, jobId, attempt, token, cancellationToken);
        var key = Hash(query);
        var id = AiAudienceToolReceiptStore.PageId(jobId, key);
        if (await ToolReceipts.ReadAsync(id, cancellationToken) is { Statistics: { } cached } receipt)
        {
            return new() { Data = JsonNode.Parse(cached.Text), Evidence = cached, NextPage = receipt.NextCursor };
        }
        OperationsQuestionToolPage page;
        try
        {
            page = await Questions!.ReadStatisticsAsync(job, query, "q" + key[..24], cancellationToken);
        }
        catch (InfrastructureException error) when (error.StatusCode is 400 or 404 or 409 or 410)
        {
            return new() { Error = error.StatusCode == 400 ? "REQUEST_INVALID" : "AI_SOURCE_UNAVAILABLE" };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new() { Error = "AI_SOURCE_UNAVAILABLE" };
        }
        if (page.Error is not null || page.Evidence is not { } evidence)
        {
            return page;
        }
        var written = await PublishToolReceiptAsync(job, new()
        {
            Id = id, JobId = job.Id, WindowKey = key, Revision = job.Snapshot.SourceFingerprint, NextCursor = page.NextPage,
            EvidenceIds = [evidence.Id], Statistics = evidence
        }, workerId, attempt, token, cancellationToken);
        return new() { Data = JsonNode.Parse(written.Statistics!.Text), Evidence = written.Statistics, NextPage = written.NextCursor };
    }

    /// <summary>保存问答工具真实运行状态，按工具调用 ID 合并重试。</summary>
    public async Task<AiCheckpointAcknowledgement> SaveOperationsActivityAsync(string workerId, string jobId, int attempt, string token,
        OperationsQuestionActivity activity, CancellationToken cancellationToken)
    {
        if (activity.Id is not { Length: > 0 and <= 200 } || activity.State is not ("Running" or "Completed" or "Failed") ||
            activity.Tool is not ("read_report_analytics" or "read_audience_evidence" or "list_audience_archives" or
                "read_audience_archive" or "find_hotspots" or "prepare_operations_answer" or "request_clarification" or "unknown") ||
            activity.InputJson?.Length > OperationsQuestionInput.MAX_ACTIVITY_DETAILS_LENGTH ||
            activity.OutputJson?.Length > OperationsQuestionInput.MAX_ACTIVITY_DETAILS_LENGTH || activity.Error?.Length > 500)
        {
            throw AiErrors.CreateException("AI_RESPONSE_INVALID", 400);
        }
        await using var guard = await LockAsync(jobId, cancellationToken);
        var job = await RequireQuestionAsync(workerId, jobId, attempt, token, cancellationToken, verifyArchiveScope: false);
        if ((!job.RequestInFlight && !job.UnsettledModelRequest) || activity.Id != job.ModelRequests.ToString(CultureInfo.InvariantCulture))
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        var activities = job.OperationsQuestionActivities;
        var position = activities.FindIndex(value => value.Id == activity.Id);
        if (position >= 0)
        {
            if (activities[position].Tool != activity.Tool)
            {
                throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
            }
            if (activities[position] == activity || activities[position].State != "Running")
            {
                return new() { Sequence = job.CheckpointSequence, State = job.State };
            }
            activities[position] = activity;
        }
        else
        {
            if (activities.Count >= OperationsQuestionInput.MAX_TOOL_CALLS)
            {
                throw AiErrors.CreateException("AI_CALL_LIMIT_REACHED", 409);
            }
            activities.Add(activity);
        }
        await RequireQuestionWriteAsync(job, Updates.Set(value => value.OperationsQuestionActivities, activities), cancellationToken);
        return new() { Sequence = job.CheckpointSequence, State = job.State };
    }

    /// <summary>在已预留的流式请求上幂等写入正文分片。</summary>
    public async Task<AiCheckpointAcknowledgement> AppendOperationsAnswerAsync(string workerId, string jobId, int attempt, string token,
        OperationsQuestionDelta delta, CancellationToken cancellationToken)
    {
        if (delta.Offset < 0 || delta.Text is not { Length: > 0 and <= OperationsQuestionInput.MAX_DELTA_LENGTH } ||
            (long)delta.Offset + delta.Text.Length > OperationsQuestionInput.MAX_ANSWER_LENGTH)
        {
            throw AiErrors.CreateException("AI_RESPONSE_INVALID", 400);
        }
        await using var guard = await LockAsync(jobId, cancellationToken);
        var job = await RequireQuestionAsync(workerId, jobId, attempt, token, cancellationToken, verifyArchiveScope: false);
        if ((!job.RequestInFlight && !job.UnsettledModelRequest) || job.ModelRequests != delta.RequestNumber ||
            job.Result.OperationsAnswer is not { Text.Length: 0, Clarification: null })
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        var draft = job.OperationsQuestionDraft;
        if (delta.Offset > draft.Length)
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        var overlap = Math.Min(delta.Text.Length, draft.Length - delta.Offset);
        if (!draft.AsSpan(delta.Offset, overlap).SequenceEqual(delta.Text.AsSpan(0, overlap)))
        {
            throw AiErrors.CreateException("AI_JOB_CONFLICT", 409);
        }
        if (overlap < delta.Text.Length)
        {
            await RequireQuestionWriteAsync(job, Updates.Set(value => value.OperationsQuestionDraft, draft + delta.Text[overlap..]), cancellationToken);
        }
        return new() { Sequence = job.CheckpointSequence, State = job.State };
    }

    private async Task RequireQuestionWriteAsync(AiAnalysisJob job, UpdateDefinition<AiAnalysisJob> update,
        CancellationToken cancellationToken)
    {
        if (!await TryUpdateAsync(job, AiJobStateUpdates.Current(job) & AiJobStateUpdates.ValidLease, update, cancellationToken))
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
    }

    private async Task<AiAnalysisJob> RequireQuestionAsync(string workerId, string jobId, int attempt, string token,
        CancellationToken cancellationToken, bool verifyArchiveScope = true)
    {
        var job = await RequireAsync(workerId, jobId, attempt, token, cancellationToken, verifyArchiveScope);
        if (job.Purpose != AiJobPurposes.OPERATIONS_QUESTION || Questions is null)
        {
            throw AiErrors.CreateException("AI_JOB_NOT_FOUND", 404);
        }
        return job;
    }

    private async Task RequireQuestionExecutionAsync(AiAnalysisJob job, CancellationToken cancellationToken, bool verifyArchiveScope = true)
    {
        try
        {
            await (Questions ?? throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410))
                .RequireExecutionAsync(job, cancellationToken, verifyArchiveScope);
        }
        catch (InfrastructureException error) when (error.StatusCode is 403 or 404 or 409 or 410)
        {
            await InterruptAsync(job, "AI_SOURCE_UNAVAILABLE", cancellationToken);
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
    }

    private async Task ValidateQuestionResultAsync(AiAnalysisJob job, AiExecutionState execution, CancellationToken cancellationToken)
    {
        var invalid = AiErrors.CreateException("AI_RESPONSE_INVALID", 409);
        var result = execution.Result;
        if (result.Topics.Count != 0 || result.LiveMarkers.Count != 0 || result.AudiencePreferences is not null ||
            (job.Settings.MaxModelRequests > 0 && execution.ModelRequests > job.Settings.MaxModelRequests) ||
            execution.ToolCalls > OperationsQuestionInput.MAX_TOOL_CALLS ||
            (job.Settings.MaxToolCalls > 0 && execution.ToolCalls > job.Settings.MaxToolCalls))
        {
            throw invalid;
        }
        if (result.OperationsAnswer is not { } answer)
        {
            if (result.IsComplete || execution.State == "AwaitingReply")
            {
                throw invalid;
            }
            return;
        }
        if (answer.Text is null || answer.Text.Length > OperationsQuestionInput.MAX_ANSWER_LENGTH ||
            answer.EvidenceIds is not { Count: <= MAX_OPERATIONS_EVIDENCE } ||
            answer.EvidenceIds.Any(id => id is not { Length: > 0 and <= AiAudiencePreferencesValidation.MAX_EVIDENCE_ID_LENGTH }) ||
            answer.EvidenceIds.Distinct(StringComparer.Ordinal).Count() != answer.EvidenceIds.Count)
        {
            throw invalid;
        }
        if (answer.Clarification is { } clarification)
        {
            if (result.IsComplete || answer.Text.Length > 0 || answer.EvidenceIds.Count > 0 || job.OperationsQuestionDraft.Length > 0 ||
                clarification.Id != execution.ModelRequests.ToString(CultureInfo.InvariantCulture) || string.IsNullOrWhiteSpace(clarification.Question) ||
                clarification.Question.Length > 1200 || clarification.Options is not { Count: <= 3 } ||
                clarification.Options.Any(option => option is not { Length: > 0 and <= 200 }) ||
                job.OperationsQuestion!.Replies.Any(reply => reply.ClarificationId == clarification.Id))
            {
                throw invalid;
            }
            job.AudienceResultEvidence = [];
            return;
        }
        if (execution.State == "AwaitingReply" || result.IsComplete && string.IsNullOrWhiteSpace(answer.Text) ||
            answer.Text.Length > 0 && answer.Text != job.OperationsQuestionDraft ||
            job.OperationsQuestionDraft.Length > 0 && job.Result.OperationsAnswer is { } prepared &&
                !prepared.EvidenceIds.SequenceEqual(answer.EvidenceIds, StringComparer.Ordinal))
        {
            throw invalid;
        }

        var requested = answer.EvidenceIds.ToHashSet(StringComparer.Ordinal);
        var fixedEvidence = (job.AudienceInput?.Evidence ?? []).Where(evidence => requested.Contains(evidence.Id)).ToArray();
        requested.ExceptWith(fixedEvidence.Select(evidence => evidence.Id));
        var canViewAnalytics = requested.Count > 0 && job.AudienceUid is null && Audience is not null &&
            await Audience.CanViewSessionAnalyticsAsync(job.OwnerId, cancellationToken);
        var fetched = await ToolReceipts.ReadEvidenceAsync(job.Id, requested, canViewAnalytics, cancellationToken);
        var evidenceById = fixedEvidence.Concat(fetched).DistinctBy(evidence => evidence.Id, StringComparer.Ordinal)
            .ToDictionary(evidence => evidence.Id, StringComparer.Ordinal);
        if (answer.EvidenceIds.Any(id => !evidenceById.ContainsKey(id)))
        {
            throw invalid;
        }
        job.AudienceResultEvidence = answer.EvidenceIds.Select(id => evidenceById[id]).ToList();
    }
}
