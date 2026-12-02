using Microsoft.AspNetCore.DataProtection;
using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class AiProviderCatalogTests
{
    [Theory]
    [InlineData("Default", "Default", true, true)]
    [InlineData("Default", "Default", false, false)]
    [InlineData("Enabled", "Default", true, false)]
    [InlineData("Default", "High", true, false)]
    public void AgentRecoveryRequiresDefaultThinkingAndAnAllowedNonThinkingMode(string thinking, string effort, bool allowNone, bool expected)
    {
        var config = new ServerSettings();
        config.Agent.Provider = "DeepSeek";
        config.Agent.Model = "flash";
        var catalog = AiProviderCatalogs.FromLegacy(config);
        var provider = catalog.Providers.Single(p => p.Id == catalog.AgentDefaultProviderId);
        var model = provider.Models.Single() with { ReasoningEfforts = allowNone ? ["Default", "None", "High"] : ["Default", "High"] };
        config.ModelProviders = catalog with { Providers = [provider with { Models = [model] }] };
        config.Agent.ThinkingMode = thinking;
        var selection = AiProviderCatalogs.Effective(config, true, effort: effort);
        Assert.Equal(expected, AiProviderCatalogs.AllowsNonThinkingRecovery(config, selection));
    }

    [Theory]
    [InlineData("credential")]
    [InlineData("endpoint")]
    [InlineData("model")]
    [InlineData("effort")]
    [InlineData("availableModels")]
    public void MigrationKeepsDifferentCredentialsConnectionsOrPoliciesSeparate(string difference)
    {
        var keys = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());
        var settings = new ServerSettings
        {
            Ai = new() { Provider = "DeepSeek", BaseUrl = "https://example.test/v1", Model = "m", ApiKey = keys.Protect("same") }
        };
        var agent = settings.Agent;
        agent.ApiKey = keys.Protect(difference == "credential" ? "other" : "same");
        switch (difference)
        {
            case "endpoint":
                agent.BaseUrl = "https://other.example.test/v1";
                break;
            case "model":
                agent.Model = "other";
                break;
            case "effort":
                agent.ReasoningEffort = "Low";
                break;
            case "availableModels":
                agent.AvailableModels = ["extra"];
                break;
        }
        var catalog = AiProviderCatalogs.FromLegacy(settings, keys);
        Assert.Equal(2, catalog.Providers.Length);
        Assert.NotEqual(catalog.AgentDefaultProviderId, catalog.AnalyticsProviderId);
        Assert.Equal(agent.ApiKey, catalog.Providers.Single(p => p.Id == catalog.AgentDefaultProviderId).ApiKey);
    }
}
