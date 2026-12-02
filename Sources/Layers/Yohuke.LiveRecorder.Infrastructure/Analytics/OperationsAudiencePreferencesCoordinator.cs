using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Driver;
using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

internal sealed class OperationsAudiencePreferencesCoordinator(IMongoContext context, IAppPaths paths, ISettingsStore settingsStore,
    OperationsAnalyticsReportService reports, TimeProvider timeProvider, TaskEventLogStore? events = null)
{
    private static readonly FilterDefinitionBuilder<AiAnalysisJob> Filters = Builders<AiAnalysisJob>.Filter;
    private static readonly UpdateDefinitionBuilder<AiAnalysisJob> Updates = Builders<AiAnalysisJob>.Update;
    private static readonly FilterDefinition<AiAnalysisJob> ActiveRoots = Filters.Where(job =>
        job.AudienceCoordinator && job.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES && (job.State == "Queued" || job.State == "Running"));
    private static readonly FilterDefinition<AiAnalysisJob> OpenRoots = ActiveRoots & Filters.Where(job =>
        !job.CancelRequested && job.ErrorCode == null && job.AudienceStopState == null);

    private IMongoCollection<AiAnalysisJob> Jobs => context.Collection<AiAnalysisJob>("ai_analysis_jobs");
    private IMongoCollection<AiAnalysisJob> CurrentJobs => Jobs.WithReadPreference(ReadPreference.Primary);

    internal async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var activeIds = await CurrentJobs.Find(ActiveRoots).Project(job => job.Id).ToListAsync(cancellationToken);
        if (activeIds.Count > 0)
        {
            var settings = (await settingsStore.GetAsync(cancellationToken)).Ai;
            foreach (var id in activeIds)
            {
                await using var guard = await AiJobExecutionService.LockJobAsync(paths, id, cancellationToken);
                var root = await CurrentJobs.Find(ActiveRoot(id)).FirstOrDefaultAsync(cancellationToken);
                if (root is not null)
                {
                    await ReconcileRootAsync(root, settings, cancellationToken);
                }
            }
        }
        await CancelDetachedPartsAsync(cancellationToken);
    }

    internal async Task CancelAsync(string id, CancellationToken cancellationToken)
    {
        await using var guard = await AiJobExecutionService.LockJobAsync(paths, id, cancellationToken);
        while (await CurrentJobs.Find(ActiveRoot(id)).FirstOrDefaultAsync(cancellationToken) is { } root)
        {
            if (await StopAsync(root, "Cancelled", "AI_CANCELLED", cancellationToken))
            {
                return;
            }
        }
    }

    internal async Task RequireExecutionAsync(AiAnalysisJob job, CancellationToken cancellationToken)
    {
        var account = await context.Collection<UserAccount>("users").Find(value => value.Id == job.OwnerId && value.Status == "Active")
            .FirstOrDefaultAsync(cancellationToken);
        if (account is null || account.Role != "Admin" &&
            (!account.Permissions.Contains(PermissionIds.VIEW_RECORDINGS) || !account.Permissions.Contains(PermissionIds.VIEW_OPERATIONS_ANALYTICS) ||
             !account.Permissions.Contains(PermissionIds.GENERATE_ANALYTICS)) ||
            job.OperationsReportId is not { Length: > 0 } reportId || job.AudienceInput is null)
        {
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
        if (job.AudienceParentId is { } rootId &&
            !await CurrentJobs.Find(OpenRoot(rootId) & Filters.Where(root =>
                root.OwnerId == job.OwnerId && root.OperationsReportId == reportId && root.AudienceUid == job.AudienceUid &&
                root.Snapshot.SourceFingerprint == job.Snapshot.SourceFingerprint &&
                root.AudienceReportArtifactSha256 == job.AudienceReportArtifactSha256)).AnyAsync(cancellationToken))
        {
            throw AiErrors.CreateException("AI_LEASE_LOST", 409);
        }
        try
        {
            await reports.RequireVersionAsync(reportId, job.OwnerId, job.Snapshot.SourceFingerprint, cancellationToken,
                job.AudienceReportArtifactSha256, job.AudienceUid);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw AiErrors.CreateException("AI_SOURCE_UNAVAILABLE", 410);
        }
    }

    private async Task ReconcileRootAsync(AiAnalysisJob root, AiSettings settings, CancellationToken cancellationToken)
    {
        if (root.AudienceStopState is { } stopped)
        {
            await StopAsync(root, stopped, root.ErrorCode ?? "AI_PROCESS_INTERRUPTED", cancellationToken);
            return;
        }
        if (root.CancelRequested)
        {
            await StopAsync(root, "Cancelled", "AI_CANCELLED", cancellationToken);
            return;
        }

        var parts = await ReadPartsAsync(root.Id, cancellationToken);
        var failed = parts.FirstOrDefault(part => part.State is "Failed" or "Interrupted" or "Partial");
        if (root.ErrorCode is not null || failed is not null)
        {
            var errorCode = root.ErrorCode ?? failed?.ErrorCode ?? "AI_PROCESS_INTERRUPTED";
            var state = failed?.State == "Failed" || errorCode is "AI_NO_EVIDENCE" or "AI_AUDIENCE_RESULT_INVALID" ? "Failed" : "Interrupted";
            await StopAsync(root, state, errorCode, cancellationToken);
            return;
        }

        var configurationError = ConfigurationError(root, settings);
        if (configurationError is not null)
        {
            await StopAsync(root, "Interrupted", configurationError, cancellationToken);
            return;
        }
        if (root.AudienceInput is not { Evidence.Count: > 0 } input)
        {
            await StopAsync(root, "Failed", "AI_NO_EVIDENCE", cancellationToken);
            return;
        }

        var expected = OperationsAudiencePreferencesParts.Plan(input);
        if (parts.Any(part => !MatchesPart(root, part, expected)))
        {
            await StopAsync(root, "Failed", "AI_AUDIENCE_RESULT_INVALID", cancellationToken);
            return;
        }
        if (parts.Any(part => part.State == "Cancelled"))
        {
            await StopAsync(root, "Interrupted", "AI_PROCESS_INTERRUPTED", cancellationToken);
            return;
        }

        var allCompleted = parts.Count == expected.Length && parts.All(part => part.State == "Completed");
        if (parts.Count < expected.Length)
        {
            try
            {
                await RequireExecutionAsync(root, cancellationToken);
            }
            catch (InfrastructureException error) when (error.StatusCode is 404 or 409 or 410)
            {
                await StopAsync(root, "Interrupted", error.Code ?? "AI_SOURCE_UNAVAILABLE", cancellationToken);
                return;
            }
        }
        RefreshProgress(root, parts, expected.Length);
        OperationsAudiencePreferencesStages.UpdateAnalysis(root, parts, expected.Length, timeProvider.GetUtcNow().UtcDateTime);
        if (allCompleted)
        {
            await SummarizeAsync(root, input, parts, expected, cancellationToken);
            return;
        }
        if (parts.Count < expected.Length && !await EnsurePartsAsync(root, parts, expected, cancellationToken))
        {
            return;
        }
        await PersistRootAsync(root, cancellationToken);
    }

    private async Task SummarizeAsync(AiAnalysisJob root, AiAudiencePreferencesInput input, IReadOnlyList<AiAnalysisJob> parts,
        IReadOnlyList<AiAudiencePreferencesInput> expected, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        OperationsAudiencePreferencesStages.FinishAnalysis(root, parts, now);
        if (root.Context.Phase != "Publishing")
        {
            OperationsAudiencePreferencesStages.Begin(root, OperationsAudiencePreferencesStages.SUMMARIZING, now);
            root.Context.Phase = "Summarizing";
            root.LastProgressAtUtc = now;
            if (!await PersistRootAsync(root, cancellationToken))
            {
                return;
            }
        }
        try
        {
            await RequireExecutionAsync(root, cancellationToken);
        }
        catch (InfrastructureException error) when (error.StatusCode is 404 or 409 or 410)
        {
            await StopAsync(root, "Interrupted", error.Code ?? "AI_SOURCE_UNAVAILABLE", cancellationToken);
            return;
        }

        var result = Assemble(input, parts, expected, out var archiveEvidence);
        if (result is null)
        {
            await StopAsync(root, "Failed", "AI_AUDIENCE_RESULT_INVALID", cancellationToken);
            return;
        }
        now = timeProvider.GetUtcNow().UtcDateTime;
        OperationsAudiencePreferencesStages.Complete(root, OperationsAudiencePreferencesStages.SUMMARIZING, now);
        OperationsAudiencePreferencesStages.Begin(root, OperationsAudiencePreferencesStages.REPORTING, now);
        root.Context.Phase = "Publishing";
        root.LastProgressAtUtc = now;
        if (!await PersistRootAsync(root, cancellationToken))
        {
            return;
        }

        root.AudienceResultEvidence = archiveEvidence;
        var finishedAt = Finish(root, "Completed", null, result);
        OperationsAudiencePreferencesStages.Complete(root, OperationsAudiencePreferencesStages.REPORTING, finishedAt);
        await PersistRootAsync(root, cancellationToken);
    }

    private static string? ConfigurationError(AiAnalysisJob root, AiSettings settings)
    {
        if (!settings.Enabled)
        {
            return "AI_DISABLED";
        }
        return root.ProtectedProviderKey is null && (AiConnectionTestCoordinator.ConfigurationFingerprint(settings) != AiConnectionTestCoordinator.ConfigurationFingerprint(root.Settings)
            || AiSettingsSecrets.Fingerprint(settings) != root.CredentialFingerprint) ? "AI_CONFIGURATION_CHANGED" : null;
    }

    private async Task<bool> EnsurePartsAsync(AiAnalysisJob root, IReadOnlyList<AiAnalysisJob> existing,
        IReadOnlyList<AiAudiencePreferencesInput> expected, CancellationToken cancellationToken)
    {
        var existingIndexes = existing.Select(part => part.AudiencePartIndex).ToHashSet();
        for (var index = 0; index < expected.Count; index++)
        {
            if (existingIndexes.Contains(index))
            {
                continue;
            }
            if (!await CurrentJobs.Find(OpenRoot(root.Id) & AiJobStateUpdates.AtRevision(root)).AnyAsync(cancellationToken))
            {
                return false;
            }
            var input = expected[index];
            var part = new AiAnalysisJob
            {
                Id = PartId(root.Id, index), OwnerId = root.OwnerId, OwnerName = root.OwnerName, Provenance = root.Provenance,
                Purpose = root.Purpose, OperationsReportId = root.OperationsReportId, AudienceUid = root.AudienceUid,
                AudienceParentId = root.Id, AudiencePartIndex = index, AudienceReportArtifactSha256 = root.AudienceReportArtifactSha256,
                AudienceInput = input, Identity = root.Identity, Settings = root.Settings, ProtectedProviderKey = root.ProtectedProviderKey, CredentialFingerprint = root.CredentialFingerprint,
                InspectionEnabled = input.InspectionEnabled,
                TokenBudget = root.TokenBudget, Input = root.Input, CreatedAtUtc = root.CreatedAtUtc,
                Snapshot = new() { Title = root.Snapshot.Title, SourceFingerprint = root.Snapshot.SourceFingerprint, EvidenceCount = input.Evidence.Count }
            };
            part.ActiveKey = OperationsAudiencePreferencesService.ActiveKey(part);
            part.Result = new() { JobId = part.Id, Purpose = part.Purpose, SourceFingerprint = part.Snapshot.SourceFingerprint, Model = part.Settings.Model };
            try
            {
                await Jobs.InsertOneAsync(part, cancellationToken: cancellationToken);
            }
            catch (MongoWriteException error) when (error.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                var competing = await CurrentJobs.Find(job => job.Id == part.Id).FirstOrDefaultAsync(cancellationToken);
                if (competing is null || !MatchesPart(root, competing, expected))
                {
                    await StopAsync(root, "Failed", "AI_AUDIENCE_RESULT_INVALID", cancellationToken);
                    return false;
                }
            }
            if (!await CurrentJobs.Find(OpenRoot(root.Id)).AnyAsync(cancellationToken))
            {
                await CancelPartsAsync(root.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
                return false;
            }
        }
        return true;
    }

    private async Task<bool> StopAsync(AiAnalysisJob root, string state, string errorCode, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (root.AudienceStopState is null)
        {
            var current = await ReadPartsAsync(root.Id, cancellationToken);
            var count = Math.Max(root.Context.Segments.Count, current.Count);
            RefreshProgress(root, current, count);
            OperationsAudiencePreferencesStages.UpdateAnalysis(root, current, count, now);
            OperationsAudiencePreferencesStages.Stop(root, state, errorCode, now);
            root.AudienceStopState = state;
            root.ErrorCode = errorCode;
            root.CancelRequested = state == "Cancelled";
            if (!await PersistRootAsync(root, cancellationToken))
            {
                return false;
            }
        }

        await CancelPartsAsync(root.Id, now, cancellationToken);
        var parts = await ReadPartsAsync(root.Id, cancellationToken);
        var partCount = Math.Max(root.Context.Segments.Count, parts.Count);
        RefreshProgress(root, parts, partCount);
        await Task.WhenAll(parts.Select(part => OperationsAudienceAnalysisDiagnostics.RecordPartStopAsync(events, part, cancellationToken)));
        if (parts.All(part => part.State is not ("Queued" or "Running")))
        {
            Finish(root, root.AudienceStopState, root.ErrorCode, null);
        }
        return await PersistRootAsync(root, cancellationToken);
    }

    private Task CancelPartsAsync(string rootId, DateTime now, CancellationToken cancellationToken) =>
        AiJobStateUpdates.RequestCancellationAsync(Jobs, Filters.Eq(job => job.AudienceParentId, rootId), now, cancellationToken);

    private async Task CancelDetachedPartsAsync(CancellationToken cancellationToken)
    {
        var activeParts = Filters.Where(part => part.Purpose == AiJobPurposes.AUDIENCE_PREFERENCES &&
            part.AudienceParentId != null && (part.State == "Queued" || part.State == "Running"));
        using var cursor = await CurrentJobs.DistinctAsync(part => part.AudienceParentId, activeParts, cancellationToken: cancellationToken);
        var parentIds = await cursor.ToListAsync(cancellationToken);
        if (parentIds.Count == 0)
        {
            return;
        }
        var active = await CurrentJobs.Find(ActiveRoots & Filters.In(job => job.Id, parentIds.OfType<string>()))
            .Project(job => job.Id).ToListAsync(cancellationToken);
        var detached = parentIds.Except(active, StringComparer.Ordinal).ToArray();
        if (detached.Length > 0)
        {
            await AiJobStateUpdates.RequestCancellationAsync(Jobs, activeParts & Filters.In(job => job.AudienceParentId, detached),
                timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        }
    }

    private Task<List<AiAnalysisJob>> ReadPartsAsync(string id, CancellationToken cancellationToken) =>
        CurrentJobs.Find(part => part.AudienceParentId == id).SortBy(part => part.AudiencePartIndex).ToListAsync(cancellationToken);

    private static void RefreshProgress(AiAnalysisJob root, IReadOnlyList<AiAnalysisJob> parts, int totalCount)
    {
        if (parts.Any(part => part.State != "Queued"))
        {
            root.State = "Running";
            if (root.Context.Phase is not ("Summarizing" or "Publishing"))
            {
                root.Context.Phase = "Analyzing";
            }
        }
        root.Context.Segments = Enumerable.Range(0, totalCount).Select(index =>
        {
            var part = parts.FirstOrDefault(value => value.AudiencePartIndex == index);
            return new AiAnalysisSegment { Index = index, State = part?.State ?? "Pending", EvidenceCount = part?.Snapshot.EvidenceCount ?? 0 };
        }).ToList();
        root.Context.CurrentSegmentIndex = totalCount;
        root.Context.ContextCompactions = Counter(parts.Sum(part => (long)part.Context.ContextCompactions));
        root.Context.ProgressRecoveries = Counter(parts.Sum(part => (long)part.Context.ProgressRecoveries));
        root.PromptTokens = Tokens(parts.Sum(part => (decimal)part.PromptTokens));
        root.CompletionTokens = Tokens(parts.Sum(part => (decimal)part.CompletionTokens));
        root.EstimatedTokens = Tokens(parts.Sum(part => (decimal)part.EstimatedTokens));
        root.ModelRequests = Counter(parts.Sum(part => (long)part.ModelRequests));
        root.RequestRetries = Counter(parts.Sum(part => (long)part.RequestRetries));
        root.ToolCalls = Counter(parts.Sum(part => (long)part.ToolCalls));
        if (totalCount > 0)
        {
            root.Progress = Math.Max(root.Progress, Math.Min(99, parts.Sum(part => part.Progress) / totalCount));
        }
        var latest = parts.Select(part => part.LastProgressAtUtc).Max();
        if (latest is not null && (root.LastProgressAtUtc is null || latest > root.LastProgressAtUtc))
        {
            root.LastProgressAtUtc = latest;
        }
    }

    private DateTime Finish(AiAnalysisJob root, string state, string? errorCode, AiAudiencePreferencesResult? result)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        root.State = state;
        root.ErrorCode = errorCode;
        root.ActiveKey = null;
        root.LastProgressAtUtc = now;
        root.FinishedAtUtc = now;
        root.Result.AudiencePreferences = result;
        root.Result.IsComplete = result is not null;
        root.Result.CompletedAtUtc = result is null ? null : now;
        if (result is not null)
        {
            root.Progress = 100;
            root.Context.Phase = "Completed";
        }
        return now;
    }

    private async Task<bool> PersistRootAsync(AiAnalysisJob root, CancellationToken cancellationToken)
    {
        var result = await Jobs.UpdateOneAsync(ActiveRoot(root.Id) & AiJobStateUpdates.AtRevision(root),
            AiJobStateUpdates.Advance(Updates.Set(job => job.State, root.State).Set(job => job.ActiveKey, root.ActiveKey)
                .Set(job => job.ErrorCode, root.ErrorCode).Set(job => job.AudienceStopState, root.AudienceStopState)
                .Set(job => job.CancelRequested, root.CancelRequested)
                .Set(job => job.Context, root.Context).Set(job => job.Result, root.Result).Set(job => job.Progress, root.Progress)
                .Set(job => job.AudienceResultEvidence, root.AudienceResultEvidence)
                .Set(job => job.Stages, root.Stages)
                .Set(job => job.PromptTokens, root.PromptTokens).Set(job => job.CompletionTokens, root.CompletionTokens)
                .Set(job => job.EstimatedTokens, root.EstimatedTokens).Set(job => job.ModelRequests, root.ModelRequests)
                .Set(job => job.RequestRetries, root.RequestRetries).Set(job => job.ToolCalls, root.ToolCalls)
                .Set(job => job.LastProgressAtUtc, root.LastProgressAtUtc).Set(job => job.FinishedAtUtc, root.FinishedAtUtc)),
            cancellationToken: cancellationToken);
        if (result.MatchedCount == 0)
        {
            return false;
        }
        root.ExecutionRevision++;
        return true;
    }

    private static AiAudiencePreferencesResult? Assemble(AiAudiencePreferencesInput input, IReadOnlyList<AiAnalysisJob> parts,
        IReadOnlyList<AiAudiencePreferencesInput> expected, out List<AiAudienceEvidence> archiveEvidence)
    {
        archiveEvidence = [];
        var byId = new Dictionary<string, AiAudienceEvidence>(StringComparer.Ordinal);
        foreach (var item in input.Evidence)
        {
            if (!byId.TryAdd(item.Id, item))
            {
                return null;
            }
        }
        var results = new List<AiAudiencePreferencesResult>(parts.Count);
        foreach (var part in parts)
        {
            var result = part.Result.AudiencePreferences;
            var partInput = expected[part.AudiencePartIndex];
            if (!part.Result.IsComplete || result is null || !AiAudiencePreferencesValidation.IsValid(result,
                    partInput with { Evidence = [.. partInput.Evidence, .. part.AudienceResultEvidence] }))
            {
                return null;
            }
            foreach (var item in part.AudienceResultEvidence)
            {
                if (byId.TryAdd(item.Id, item))
                {
                    archiveEvidence.Add(item);
                }
                else if (byId[item.Id] != item)
                {
                    return null;
                }
            }
            results.Add(result);
        }
        return OperationsAudiencePreferencesParts.Assemble(input with { Evidence = [.. input.Evidence, .. archiveEvidence] }, results);
    }

    private static bool MatchesPart(AiAnalysisJob root, AiAnalysisJob part, IReadOnlyList<AiAudiencePreferencesInput> expected) =>
        part.AudiencePartIndex >= 0 && part.AudiencePartIndex < expected.Count && part.Id == PartId(root.Id, part.AudiencePartIndex)
        && part.Purpose == root.Purpose && part.OwnerId == root.OwnerId && part.OperationsReportId == root.OperationsReportId
        && part.AudienceUid == root.AudienceUid && part.AudienceReportArtifactSha256 == root.AudienceReportArtifactSha256
        && part.Snapshot.SourceFingerprint == root.Snapshot.SourceFingerprint && part.AudienceInput is { } partInput
        && partInput.Section == expected[part.AudiencePartIndex].Section && partInput.Scope == expected[part.AudiencePartIndex].Scope
        && partInput.Language == expected[part.AudiencePartIndex].Language && partInput.UsesOriginalDanmu == expected[part.AudiencePartIndex].UsesOriginalDanmu
        && part.InspectionEnabled == expected[part.AudiencePartIndex].InspectionEnabled
        && partInput.InspectionEnabled == part.InspectionEnabled
        && partInput.Evidence.SequenceEqual(expected[part.AudiencePartIndex].Evidence)
        && (partInput.ArchiveSources is null ? expected[part.AudiencePartIndex].ArchiveSources is null :
            expected[part.AudiencePartIndex].ArchiveSources is { } sources && partInput.ArchiveSources.SequenceEqual(sources));

    private static FilterDefinition<AiAnalysisJob> ActiveRoot(string id) => ActiveRoots & Filters.Eq(job => job.Id, id);
    private static FilterDefinition<AiAnalysisJob> OpenRoot(string id) => OpenRoots & Filters.Eq(job => job.Id, id);

    private static string PartId(string id, int index) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id + ":" + index.ToString(CultureInfo.InvariantCulture))))[..32];

    private static int Counter(long value) => (int)Math.Clamp(value, 0, int.MaxValue);

    private static long Tokens(decimal value) => (long)Math.Clamp(value, 0, long.MaxValue);
}
