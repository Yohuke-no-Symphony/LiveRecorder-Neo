using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Agent;

/// <summary>执行一轮独立会话，按工具回执与本地检查点恢复。</summary>
public static class AgentJobRunner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly HttpClient Provider = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>使用限定到本回合租约的 HTTP 客户端和节点私有会话目录执行任务。</summary>
    public static async Task RunAsync(HttpClient authenticatedJobClient, JsonObject assignment, string workspaceDirectory, CancellationToken cancellationToken)
    {
        var api = authenticatedJobClient;
        var ct = cancellationToken;
        await using var workspaceLock = await AgentWorkspace.LockAsync(workspaceDirectory, ct);
        if (assignment["kind"]?.ToString() == "cleanup")
        {
            if (Directory.Exists(workspaceDirectory))
            {
                Directory.Delete(workspaceDirectory, true);
            }
            await ProgressAsync(api, new()
            {
                ["state"] = "Completed"
            }, ct);
            return;
        }
        var workspace = new AgentWorkspace(workspaceDirectory, assignment["turnId"]!.ToString());
        try
        {
            var input = await api.GetFromJsonAsync<JsonObject>("input", ct) ?? throw new InvalidDataException("Missing Agent assignment.");
            await workspace.InitializeAsync(assignment, api, input["imports"] as JsonArray, ct);
            await ExecuteAsync(api, workspace, input, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException or JsonException or InvalidOperationException
            or UnauthorizedAccessException or OperationCanceledException or AgentContextLengthException or FormatException)
        {
            var message = error is AgentContextLengthException ? "AI_CONTEXT_LENGTH_EXCEEDED" : error.Message;
            await ProgressAsync(api, new()
            {
                ["state"] = "Interrupted",
                ["error"] = message
            }, ct);
        }
    }

    private static async Task ExecuteAsync(HttpClient api, AgentWorkspace workspace, JsonObject input, CancellationToken ct)
    {
        var systemPrompt = input["systemPrompt"]?.GetValue<string>() ?? AgentSystemPrompt.DEFAULT;
        var model = input["settings"]!.Deserialize<AiSettings>(Json)!;
        var client = new AgentModelClient(Provider, model, input["apiKey"]?.ToString() ?? "");
        var allowNonThinkingRecovery = input["allowNonThinkingRecovery"]?.GetValue<bool>() == true;
        var tools = input["tools"]!.DeepClone().AsArray();
        foreach (var local in AgentWorkspace.Tools())
        {
            tools.Add(local!.DeepClone());
        }
        var generation = input["resumeCount"]?.GetValue<int>() ?? 0;
        var state = File.Exists(workspace.Journal) ? JsonNode.Parse(await File.ReadAllTextAsync(workspace.Journal, ct))!.AsObject() : new JsonObject();
        if (state.Count == 0)
        {
            state["messages"] = new JsonArray();
            state["history"] = input["history"]!.DeepClone();
            var saved = input["initialDraft"]?.ToString() ?? "";
            if (input["requiresJournal"]?.GetValue<bool>() == true || saved.Length != 0 && input["migrated"]?.GetValue<bool>() != true)
            {
                throw new InvalidDataException("The worker could not find the journal for this turn. Check the configured workspace directory.");
            }
            state["draft"] = saved.Length > 0 ? saved + "\n\n" : "";
            if (saved.Length > 0)
            {
                state["messages"]!.AsArray().Add(new JsonObject { ["role"] = "assistant", ["content"] = saved });
                state["messages"]!.AsArray().Add(new JsonObject { ["role"] = "user", ["content"] = "Continue this migrated conversation from its saved response." });
            }
            state["generation"] = generation;
        }
        if (state["modelPending"]?.GetValue<bool>() == true)
        {
            if (state["generation"]!.GetValue<int>() == generation)
            {
                throw new InvalidDataException("The previous model call has an unknown outcome. Continue to request another response.");
            }
            state["modelPending"] = false;
            if (state["draft"]?.ToString() is { Length: > 0 } partial)
            {
                state["messages"]!.AsArray().Add(new JsonObject { ["role"] = "assistant", ["content"] = partial });
                state["messages"]!.AsArray().Add(new JsonObject { ["role"] = "user", ["content"] = "Continue from the saved partial response." });
            }
        }
        state.Remove("outputContinuations");
        if (state["generation"]?.GetValue<int>() != generation)
        {
            state.Remove("lengthStreak");
        }
        state["generation"] = generation;
        var completedTools = state["completedTools"] as JsonObject;
        if (completedTools is null)
        {
            completedTools = new();
            state["completedTools"] = completedTools;
        }
        var messages = state["messages"]!.AsArray();
        var draft = state["draft"]!.ToString();
        var lastSent = DateTime.MinValue;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (state["completion"] is JsonObject response)
            {
                if (response["tool_calls"] is not JsonArray { Count: > 0 } calls)
                {
                    if (string.IsNullOrWhiteSpace(response["content"]?.ToString()))
                    {
                        throw new InvalidDataException("The model returned an empty answer.");
                    }
                    await workspace.SnapshotAsync(ct);
                    var saved = await ProgressAsync(api, new()
                    {
                        ["state"] = "Completed",
                        ["draft"] = draft,
                        ["guidanceCount"] = state["guidanceCount"]?.DeepClone() ?? 0
                    }, ct);
                    if (saved["state"]?.ToString() == "Completed")
                    {
                        if (saved["generateTitle"]?.GetValue<bool>() == true)
                        {
                            var question = input["titleQuestion"]?.GetValue<string>() ?? input["question"]!.ToString();
                            await AgentTitleGenerator.GenerateAsync(api, client, question, draft, ct);
                        }
                        return;
                    }
                    state.Remove("completion");
                    await Save();
                    continue;
                }
                await ProgressAsync(api, new()
                {
                    ["draft"] = draft
                }, ct);
                if (calls.Count > 1 && calls.Any(call => call?["function"]?["name"]?.ToString() == AgentUserInput.TOOL_NAME))
                {
                    foreach (var rejected in calls)
                    {
                        var callId = rejected?["id"]?.ToString() ?? throw new InvalidDataException("Missing tool call ID.");
                        messages.Add(new JsonObject
                        {
                            ["role"] = "tool",
                            ["tool_call_id"] = callId,
                            ["content"] = """{"error":"No tools in this batch were executed. Call request_user_input alone, then decide the next action after the operator answers."}"""
                        });
                    }
                    state["toolCount"] = (state["toolCount"]?.GetValue<int>() ?? 0) + 1;
                    state.Remove("completion");
                    await Save();
                    continue;
                }
                var index = state["nextTool"]?.GetValue<int>() ?? 0;
                while (index < calls.Count)
                {
                    var call = calls[index]!;
                    var id = call["id"]?.ToString() ?? throw new InvalidDataException("Missing tool call ID.");
                    var name = call["function"]?["name"]?.ToString() ?? "";
                    var callKey = state["round"]!.ToString() + "-" + index;
                    JsonNode? value;
                    try
                    {
                        if (model.MaxToolCalls > 0 && (state["toolCount"]?.GetValue<int>() ?? 0) >= model.MaxToolCalls)
                        {
                            throw new InvalidDataException("AI_CALL_LIMIT_REACHED");
                        }
                        var args = JsonNode.Parse(call["function"]?["arguments"]?.ToString() ?? "{}")?.AsObject() ?? throw new InvalidDataException("Missing tool arguments.");
                        var signature = AgentOutputContinuation.ToolSignature(name, args);
                        if (state["recoveringTools"]?.GetValue<bool>() == true && completedTools[signature] is JsonObject previousReceipt)
                        {
                            messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = previousReceipt.ToJsonString() });
                            state["nextTool"] = ++index;
                            await Save();
                            continue;
                        }
                        var request = new JsonObject { ["name"] = name, ["arguments"] = args };
                        var receipt = await CallAsync(api, callKey, request, ct);
                        if (receipt["state"]?.ToString() == "AwaitingUserInput")
                        {
                            return;
                        }
                        if (receipt["state"]?.ToString() == "AwaitingApproval")
                        {
                            await ProgressAsync(api, new()
                            {
                                ["state"] = "AwaitingApproval",
                                ["draft"] = draft
                            }, ct);
                            return;
                        }
                        if (AgentWorkspace.IsLocal(name) && receipt["state"]?.ToString() == "Running")
                        {
                            if (state["localResult"] is null)
                            {
                                if (state["localPending"]?.ToString() == callKey && name == "run_python")
                                {
                                    state["localResult"] = new JsonObject { ["error"] = "Previous script outcome unknown. Inspect workspace files before deciding to run again." };
                                }
                                else
                                {
                                    state["localPending"] = callKey;
                                    await Save();
                                    try
                                    {
                                        state["localResult"] = await workspace.ExecuteAsync(name, args, api, ct);
                                    }
                                    catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                                    {
                                        state["localResult"] = new JsonObject { ["error"] = e.Message };
                                    }
                                }
                                await Save();
                            }
                            request["result"] = state["localResult"]!.DeepClone();
                            receipt = await CallAsync(api, callKey, request, ct);
                        }
                        value = receipt["value"]?.DeepClone();
                        if (name != AgentUserInput.TOOL_NAME && !AgentWorkspace.IsLocal(name) && receipt["state"]?.ToString() == "Completed")
                        {
                            var file = await workspace.CacheAsync(callKey, value, ct);
                            value = CacheReference(file, value);
                        }
                        if (receipt["state"]?.ToString() == "Completed")
                        {
                            state.Remove("lengthStreak");
                            var reference = new JsonObject { ["alreadyCompleted"] = true, ["previousCall"] = callKey };
                            if (value is JsonObject result && result["cacheFile"] is JsonValue file)
                            {
                                reference["cacheFile"] = file.DeepClone();
                            }
                            completedTools[signature] = name == AgentUserInput.TOOL_NAME ? value?.DeepClone() : reference;
                        }
                    }
                    catch (Exception e) when (e is JsonException or InvalidOperationException or InvalidDataException or FormatException ||
                        e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound })
                    {
                        value = new JsonObject { ["error"] = e.Message };
                    }
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = value?.ToJsonString() ?? "null" });
                    state["toolCount"] = (state["toolCount"]?.GetValue<int>() ?? 0) + 1;
                    state["nextTool"] = ++index;
                    state.Remove("localPending");
                    state.Remove("localResult");
                    await Save();
                }
                state.Remove("completion");
                state.Remove("nextTool");
                await Save();
            }
            var progress = await ProgressAsync(api, new()
            {
                ["draft"] = draft
            }, ct);
            if (progress["cancelRequested"]?.GetValue<bool>() == true)
            {
                return;
            }
            var round = (state["round"]?.GetValue<int>() ?? 0) + 1;
            if (model.MaxModelRequests > 0 && round > model.MaxModelRequests)
            {
                throw new InvalidDataException("AI_CALL_LIMIT_REACHED");
            }
            var guidance = progress["guidance"]?.AsArray() ?? [];
            var requestMessages = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonObject
                    {
                        ["asOfUtc"] = input["asOfUtc"]!.DeepClone(),
                        ["timeZone"] = input["timeZone"]!.DeepClone(),
                        ["history"] = state["history"]!.DeepClone(),
                        ["question"] = input["question"]!.DeepClone(),
                        ["operatorUpdates"] = guidance.DeepClone(),
                        ["sharedFiles"] = AgentWorkspace.DescribeImports(input["imports"] as JsonArray),
                        ["earlierTools"] = state["summary"]?.DeepClone()
                    }.ToJsonString(Json)
                });
            foreach (var message in messages)
            {
                requestMessages.Add(message!.DeepClone());
            }
            var recovery = state["outputRecovery"]?.ToString();
            var newGuidance = guidance.Count > (state["guidanceCount"]?.GetValue<int>() ?? 0);
            if (newGuidance)
            {
                state.Remove("recoveringTools");
                state.Remove("lengthStreak");
            }
            var lengthStreak = state["lengthStreak"]?.GetValue<int>() ?? 0;
            var requestTools = recovery == "write" && !newGuidance ? new JsonArray() : tools;
            if (recovery is not null)
            {
                AgentOutputContinuation.AppendInstructions(requestMessages, recovery, draft, model.MaxOutputTokens);
                if (lengthStreak > AgentOutputContinuation.MAX_CONTINUATIONS)
                {
                    throw new InvalidDataException("AI_OUTPUT_LIMIT_REACHED");
                }
            }
            if (model.MaxToolCalls > 0 && (state["toolCount"]?.GetValue<int>() ?? 0) >= model.MaxToolCalls)
            {
                requestTools = new JsonArray();
                requestMessages.Add(new JsonObject { ["role"] = "user", ["content"] = "Answer with the evidence already obtained." });
            }
            var cost = AiAnalysisPolicy.EstimateTokens(requestMessages.ToJsonString() + requestTools.ToJsonString());
            if (AiContextUsagePolicy.ShouldCompact(model, cost, true) && Compact(state))
            {
                await Compressed();
                continue;
            }
            state["guidanceCount"] = guidance.Count;
            state["round"] = round;
            state["modelPending"] = true;
            await Save();
            JsonObject completion;
            var previous = draft;
            try
            {
                completion = await client.CompleteAsync(requestMessages, requestTools, async piece =>
                {
                    if (piece.Length > 131072 - draft.Length)
                    {
                        var count = 131072 - draft.Length;
                        if (count > 0 && char.IsHighSurrogate(piece[count - 1]))
                        {
                            count--;
                        }
                        draft += piece[..count];
                        state["draft"] = draft;
                        await Save();
                        await ProgressAsync(api, new() { ["draft"] = draft }, ct);
                        throw new InvalidDataException("AI_OUTPUT_LIMIT_REACHED");
                    }
                    draft += piece;
                    if (DateTime.UtcNow - lastSent < TimeSpan.FromMilliseconds(250))
                    {
                        return;
                    }
                    state["draft"] = draft;
                    await Save();
                    await ProgressAsync(api, new()
                    {
                        ["draft"] = draft
                    }, ct);
                    lastSent = DateTime.UtcNow;
                }, ct, disableDefaultThinking: allowNonThinkingRecovery && state["reasoningStalled"]?.GetValue<bool>() == true);
            }
            catch (AgentOutputLimitException limit)
            {
                state["outputRecovery"] = limit.HasToolFragments ? "tools" : draft.Length > previous.Length || recovery == "write" ? "write" : "reasoning";
                lengthStreak++;
                state["lengthStreak"] = lengthStreak;
                if (allowNonThinkingRecovery && lengthStreak >= 2 && limit.HasReasoning && !limit.HasToolFragments && draft.Length == previous.Length)
                {
                    state["reasoningStalled"] = true;
                }
                state["recoveringTools"] = true;
                state["modelPending"] = false;
                state["draft"] = draft;
                state.Remove("retries");
                var nearWindow = model.ContextWindowTokens > 0 && cost >= 0.9 * (model.ContextWindowTokens - model.MaxOutputTokens);
                var hasEvidence = state["history"]!.AsArray().Count > 0 || messages.FirstOrDefault()?["tool_calls"] is JsonArray;
                if (lengthStreak <= AgentOutputContinuation.MAX_CONTINUATIONS && (model.MaxModelRequests == 0 || round < model.MaxModelRequests) &&
                    (nearWindow || lengthStreak >= 2) && hasEvidence && Compact(state))
                {
                    await Compressed();
                }
                else
                {
                    await Save();
                }
                await ProgressAsync(api, new() { ["draft"] = draft }, ct);
                continue;
            }
            catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
            {
                throw new InvalidDataException("AI_REQUEST_TIMEOUT", error);
            }
            catch (HttpRequestException error) when (draft == previous && error.StatusCode == System.Net.HttpStatusCode.TooManyRequests &&
                (state["retries"]?.GetValue<int>() ?? 0) < model.MaxRequestRetries)
            {
                var retries = (state["retries"]?.GetValue<int>() ?? 0) + 1;
                state["retries"] = retries;
                state["modelPending"] = false;
                await Save();
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(16, retries * 2)), ct);
                continue;
            }
            catch (AgentContextLengthException) when (draft == previous && Compact(state))
            {
                state["modelPending"] = false;
                await Compressed();
                continue;
            }
            if (completion["tool_calls"] is JsonArray { Count: > 0 } && requestTools.Count == 0)
            {
                throw new InvalidDataException("AI_CALL_LIMIT_REACHED");
            }
            state.Remove("retries");
            state.Remove("outputRecovery");
            if (draft.Length > previous.Length)
            {
                state.Remove("lengthStreak");
            }
            messages.Add(completion.DeepClone());
            state["completion"] = completion;
            state["draft"] = draft;
            state["modelPending"] = false;
            await Save();
        }

        async Task Compressed()
        {
            var count = (state["compactionCount"]?.GetValue<int>() ?? 0) + 1;
            state["compactionCount"] = count;
            await Save();
            await ProgressAsync(api, new()
            {
                ["compactionCount"] = count
            }, ct);
        }

        Task Save() => AgentWorkspace.AtomicTextAsync(workspace.Journal, state.ToJsonString(), ct);
    }

    private static JsonObject CacheReference(string path, JsonNode? value)
    {
        var json = value?.ToJsonString() ?? "null";
        var result = new JsonObject { ["cacheFile"] = path };
        if (json.Length <= 16000)
        {
            result["data"] = value?.DeepClone();
        }
        else
        {
            result["preview"] = json[..12000];
            result["truncated"] = true;
        }
        return result;
    }

    private static bool Compact(JsonObject state)
    {
        var history = state["history"]!.AsArray();
        var summaries = state["summary"] as JsonArray;
        if (summaries is null)
        {
            summaries = [];
            state["summary"] = summaries;
        }
        if (history.Count > 0)
        {
            var prior = history[0]!;
            var answer = prior["answer"]?.ToString() ?? "";
            var entry = new JsonObject
            {
                ["asOfUtc"] = prior["asOfUtc"]?.DeepClone(),
                ["question"] = SummarizeMessage(prior["question"]),
                ["answer"] = answer[..Math.Min(answer.Length, 500)]
            };
            if (prior["operatorUpdates"] is JsonArray updates)
            {
                entry["operatorUpdates"] = new JsonArray(updates.TakeLast(4).Select(SummarizeMessage).ToArray());
            }
            if (prior["evidence"] is JsonArray evidence)
            {
                entry["cacheFiles"] = new JsonArray(evidence.TakeLast(4).Select(item => item?["cacheFile"]?.DeepClone()).ToArray());
            }
            if (prior["userInputs"] is JsonArray { Count: > 0 } inputs)
            {
                entry["userInputs"] = new JsonArray(inputs.TakeLast(4).Select(SummarizeUserInput).ToArray());
            }
            history.RemoveAt(0);
            summaries.Add(entry);
            if (summaries.Count > 16)
            {
                summaries.RemoveAt(0);
            }
            return true;
        }
        var messages = state["messages"]!.AsArray();
        if (messages.Count == 0)
        {
            if (summaries.Count == 0)
            {
                return false;
            }
            summaries.RemoveAt(0);
            return true;
        }
        var first = messages[0];
        messages.RemoveAt(0);
        if (first?["tool_calls"] is JsonArray calls)
        {
            foreach (var call in calls)
            {
                if (messages.Count == 0 || messages[0]?["role"]?.ToString() != "tool")
                {
                    break;
                }
                var result = messages[0]!["content"]!.ToString();
                var args = call?["function"]?["arguments"]?.ToString() ?? "";
                summaries.Add(new JsonObject
                {
                    ["tool"] = call?["function"]?["name"]?.DeepClone(),
                    ["query"] = args[..Math.Min(args.Length, 320)],
                    ["result"] = result[..Math.Min(result.Length, 500)]
                });
                messages.RemoveAt(0);
            }
        }
        while (summaries.Count > 16)
        {
            summaries.RemoveAt(0);
        }
        return true;
    }

    private static JsonNode SummarizeMessage(JsonNode? message)
    {
        const int TEXT_LIMIT = 320;
        if (message is not JsonObject obj || obj["parts"] is not JsonArray parts)
        {
            var text = message?.ToString() ?? "";
            return JsonValue.Create(text[..Math.Min(text.Length, TEXT_LIMIT)]);
        }
        var result = new JsonArray();
        var remaining = TEXT_LIMIT;
        foreach (var part in parts)
        {
            if (part is JsonObject reference)
            {
                result.Add(reference.DeepClone());
            }
            else if (remaining > 0 && part is JsonValue value && value.TryGetValue<string>(out var text))
            {
                var length = Math.Min(text.Length, remaining);
                result.Add(text[..length]);
                remaining -= length;
            }
        }
        return new JsonObject { ["parts"] = result };
    }

    private static JsonObject SummarizeUserInput(JsonNode? input)
    {
        var question = input?["question"]?.ToString() ?? "";
        var answer = input?["answer"]?["text"]?.ToString() ?? "";
        return new()
        {
            ["question"] = question[..Math.Min(question.Length, 320)],
            ["answer"] = new JsonObject
            {
                ["kind"] = input?["answer"]?["kind"]?.DeepClone(),
                ["text"] = answer[..Math.Min(answer.Length, 500)]
            }
        };
    }

    private static Task<JsonObject> ProgressAsync(HttpClient api, JsonObject body, CancellationToken ct) => PostAsync(api, "progress", body, ct);
    private static Task<JsonObject> CallAsync(HttpClient api, string id, JsonObject body, CancellationToken ct) => PostAsync(api, "tools/" + id, body, ct);

    private static async Task<JsonObject> PostAsync(HttpClient api, string url, JsonObject body, CancellationToken ct)
    {
        using var response = await api.PostAsJsonAsync(url, body, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? throw new InvalidDataException("Missing coordinator response.");
    }
}
