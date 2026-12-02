using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.AI;

internal sealed class AiProviderRequests(IAiChatClient client, TimeProvider timeProvider)
{
    internal async Task<AiCompletion> CompleteAsync(AiAnalysisJob job, string apiKey, JsonArray messages, JsonArray tools,
        int estimatedInput, AiAnalysisMemory memory, IAiRunCheckpoint checkpoint, CancellationToken cancellationToken,
        bool singleRequestScope = false, bool settleWithTurn = false,
        Func<int, CancellationToken, Task<AiCompletion>>? stream = null, bool retryingOutput = false)
    {
        var retries = 0;
        var retriesBeforeRecovery = singleRequestScope ? job.RequestRetries : 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReachedModelLimit(job) || stream is null && ReachedToolLimit(job))
            {
                throw new AiProviderException("AI_CALL_LIMIT_REACHED");
            }
            var outputLimit = job.Settings.MaxOutputTokens;
            var recordOutputRetry = retryingOutput && retries == 0;
            job.ModelRequests++;
            if (retries > 0)
            {
                job.RequestRetries++;
            }
            job.ReservedTokens = (long)estimatedInput + outputLimit;
            job.RequestInFlight = true;
            try
            {
                await checkpoint.SaveAsync(job, cancellationToken);
            }
            catch
            {
                job.ModelRequests--;
                if (retries > 0)
                {
                    job.RequestRetries--;
                }
                job.ReservedTokens = 0;
                job.RequestInFlight = false;
                throw;
            }
            AiCompletion completion;
            try
            {
                completion = await (stream is null
                    ? client.CompleteAsync(job.Settings, apiKey, messages, tools, outputLimit, cancellationToken)
                    : stream(outputLimit, cancellationToken));
            }
            catch (AiProviderException error)
            {
                Account(job, error.PromptTokens, error.CompletionTokens, error.UnknownOutcome, estimatedInput, outputLimit);
                if (recordOutputRetry)
                {
                    job.RequestRetries++;
                }
                Calibrate(memory, estimatedInput, error.PromptTokens);
                job.ErrorCode = error.Code;
                if (settleWithTurn || job.Purpose == AiJobPurposes.LIVE_MARKERS && error.Code == "AI_OUTPUT_LIMIT_REACHED")
                {
                    throw;
                }
                await checkpoint.SaveMemoryAsync(job, memory, cancellationToken);
                var recordedRetries = retriesBeforeRecovery + retries;
                if ((singleRequestScope || job.Purpose == AiJobPurposes.LIVE_MARKERS) && error.UnknownOutcome || !error.Retryable || recordedRetries >= job.Settings.MaxRequestRetries)
                {
                    throw;
                }
                if (ReachedLimit(job))
                {
                    throw new AiProviderException("AI_CALL_LIMIT_REACHED");
                }
                var seconds = Math.Min(30, Math.Pow(2, Math.Min(recordedRetries, 5)));
                await Task.Delay(TimeSpan.FromSeconds(seconds), timeProvider, cancellationToken);
                retries++;
                continue;
            }
            Account(job, completion.PromptTokens, completion.CompletionTokens, true, estimatedInput, outputLimit);
            if (recordOutputRetry)
            {
                job.RequestRetries++;
            }
            Calibrate(memory, estimatedInput, completion.PromptTokens);
            job.ErrorCode = null;
            if (!settleWithTurn)
            {
                await checkpoint.SaveAsync(job, cancellationToken);
            }
            return completion;
        }
    }

    internal static bool ReachedLimit(AiAnalysisJob job) =>
        ReachedModelLimit(job) || ReachedToolLimit(job);

    private static bool ReachedModelLimit(AiAnalysisJob job) =>
        job.Settings.MaxModelRequests != 0 && job.ModelRequests >= job.Settings.MaxModelRequests;

    private static bool ReachedToolLimit(AiAnalysisJob job) =>
        job.Settings.MaxToolCalls != 0 && job.ToolCalls >= job.Settings.MaxToolCalls;

    private static void Account(AiAnalysisJob job, long? prompt, long? completion, bool estimateMissing, int estimatedInput, int outputLimit)
    {
        job.PromptTokens += prompt ?? 0;
        job.CompletionTokens += completion ?? 0;
        if (estimateMissing)
        {
            job.EstimatedTokens += (prompt is null ? (long)estimatedInput : 0) + (completion is null ? (long)outputLimit : 0);
        }
        job.ReservedTokens = 0;
        job.RequestInFlight = false;
    }

    private static void Calibrate(AiAnalysisMemory memory, int rawInput, long? promptTokens)
    {
        if (promptTokens is > 0)
        {
            memory.LastRawInputEstimate = rawInput;
            memory.LastPromptTokens = promptTokens;
        }
    }
}
