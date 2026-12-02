using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence.Migrations;

/// <summary>在首次安装或升级时初始化主站 Agent 提示词。</summary>
[Migration("0.4", "0.5")]
internal sealed class AgentSystemPromptMigration(StartupConfigurationStore configuration, ISettingsStore store) : IMigration
{
    public async Task PrepareAsync(MigrationContext context, CancellationToken ct)
    {
        if (context.InstallingSettings is { } installing)
        {
            Initialize(installing);
        }
        else if (string.IsNullOrWhiteSpace(SavedText()))
        {
            await store.UpdateAsync(Initialize, ct);
        }
    }

    public Task MigrateAsync(MigrationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task VerifyAsync(MigrationContext context, CancellationToken ct)
    {
        var text = context.InstallingSettings is { } installing ? installing.AgentSystemPrompt : SavedText();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("The Agent system prompt was not initialized.");
        }
        return Task.CompletedTask;
    }

    private static ServerSettings Initialize(ServerSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.AgentSystemPrompt))
        {
            settings.AgentSystemPrompt = AgentSystemPrompt.DEFAULT;
        }
        return settings;
    }

    private string? SavedText() => configuration.GetSnapshot().AdditionalProperties.TryGetValue("agentSystemPrompt", out var saved)
        ? saved.GetString() : null;
}
