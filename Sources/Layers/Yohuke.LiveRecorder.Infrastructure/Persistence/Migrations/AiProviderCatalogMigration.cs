using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

/// <summary>将分析和 Agent 的旧连接变为独立实例，固定可恢复任务使用的模型和密钥。</summary>
[Migration("0.3", "0.4")]
internal sealed class AiProviderCatalogMigration(StartupConfigurationStore configuration, ISettingsStore store, ISecretProtector protector) : IMigration
{
    public async Task PrepareAsync(MigrationContext context, CancellationToken ct)
    {
        var settings = context.InstallingSettings ?? await store.GetAsync(ct);
        if (settings.ModelProviders is not null)
        {
            return;
        }
        var keys = context.InstallingProtector ?? protector;
        settings.ModelProviders = AiProviderCatalogs.FromLegacy(settings, keys);
        VerifyRole(settings, settings.Ai, false, keys);
        VerifyRole(settings, settings.Agent, true, keys);
        settings.Ai.ProviderId = settings.ModelProviders.AnalyticsProviderId;
        settings.Agent.ProviderId = settings.ModelProviders.AgentDefaultProviderId;
        if (context.InstallingSettings is null)
        {
            await configuration.SaveSettingsAsync(settings, ct);
        }
    }

    public async Task MigrateAsync(MigrationContext context, CancellationToken ct)
    {
        var settings = context.InstallingSettings ?? (configuration.HasSettings ? configuration.ReadSettings() : null);
        if (settings is null)
        {
            return;
        }
        var jobs = context.Database.GetCollection<AiAnalysisJob>("ai_analysis_jobs");
        var legacy = AiSettingsSecrets.Fingerprint(settings.Ai);
        var endpoint = AiAnalysisPolicy.Endpoint(settings.Ai.BaseUrl);
        using var pending = await jobs.Find(j => j.ProtectedProviderKey == null && j.CredentialFingerprint == legacy &&
            (j.State == "Queued" || j.State == "Running" || j.State == "Interrupted")).ToCursorAsync(ct);
        while (await pending.MoveNextAsync(ct))
        {
            foreach (var job in pending.Current.Where(j => j.Settings.Provider == settings.Ai.Provider && AiAnalysisPolicy.Endpoint(j.Settings.BaseUrl).Equals(endpoint)))
            {
                await jobs.UpdateOneAsync(j => j.Id == job.Id && j.ProtectedProviderKey == null,
                    Builders<AiAnalysisJob>.Update.Set(j => j.ProtectedProviderKey, settings.Ai.ApiKey).Set(j => j.Settings.ProviderId, settings.Ai.ProviderId), cancellationToken: ct);
            }
        }
        var turns = context.Database.GetCollection<AgentTurn>("agent_turns");
        using var old = await turns.Find(t => t.ModelSnapshot == null && t.Kind == "chat" &&
            (t.State == "Queued" || t.State == "Running" || t.State == "AwaitingApproval" || t.State == "Interrupted")).ToCursorAsync(ct);
        while (await old.MoveNextAsync(ct))
        {
            foreach (var turn in old.Current)
            {
                var snapshot = settings.Agent.Copy();
                if (turn.Model.Length > 0)
                {
                    snapshot.Model = turn.Model;
                }
                await turns.UpdateOneAsync(t => t.Id == turn.Id && t.ModelSnapshot == null, Builders<AgentTurn>.Update
                    .Set(t => t.ProviderId, snapshot.ProviderId).Set(t => t.Model, snapshot.Model).Set(t => t.ReasoningEffort, snapshot.ReasoningEffort)
                    .Set(t => t.ModelSnapshot, snapshot), cancellationToken: ct);
            }
        }
    }

    public Task VerifyAsync(MigrationContext context, CancellationToken ct)
    {
        var saved = context.InstallingSettings ?? (configuration.HasSettings ? configuration.ReadSettings() : null);
        if (saved is not null)
        {
            if (saved.ModelProviders is null)
            {
                throw new InvalidDataException("The model provider catalogue was not saved.");
            }
            var keys = context.InstallingProtector ?? protector;
            VerifyRole(saved, saved.Ai, false, keys);
            VerifyRole(saved, saved.Agent, true, keys);
            if (context.InstallingSettings is not null)
            {
                return Task.CompletedTask;
            }
            var file = configuration.GetSnapshot().AdditionalProperties;
            foreach (var name in new[] { "ai", "agent" })
            {
                if (!file.TryGetValue(name, out var role) || role.TryGetProperty("apiKey", out _) || role.TryGetProperty("baseUrl", out _) || role.TryGetProperty("model", out _))
                {
                    throw new InvalidDataException("Legacy provider fields remain in the settings file.");
                }
            }
        }
        return Task.CompletedTask;
    }

    private static void VerifyRole(ServerSettings settings, AiSettings previous, bool agent, ISecretProtector protector)
    {
        var result = AiProviderCatalogs.Effective(settings, agent);
        AiAnalysisPolicy.Validate(result);
        var expectedKey = previous.ApiKey.Length > 0 ? protector.Unprotect(previous.ApiKey) : "";
        var actualKey = result.ApiKey.Length > 0 ? protector.Unprotect(result.ApiKey) : "";
        if (result.Model != previous.Model || result.Provider != previous.Provider || expectedKey != actualKey ||
            !AiAnalysisPolicy.Endpoint(result.BaseUrl).Equals(AiAnalysisPolicy.Endpoint(previous.BaseUrl)) ||
            !previous.AvailableModels.All(model => result.AvailableModels.Contains(model, StringComparer.Ordinal)))
        {
            throw new InvalidDataException("The migrated model provider does not match the original configuration.");
        }
    }
}
