using Microsoft.AspNetCore.DataProtection;
using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Configuration;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class AiProviderCatalogTests
{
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
