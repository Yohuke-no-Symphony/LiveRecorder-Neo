using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.AI;

/// <summary>验证模型目录，在任务创建时解析固定的供应商、凭据与模型参数。</summary>
public static class AiProviderCatalogs
{
    public static AiProviderCatalog FromLegacy(ServerSettings settings, ISecretProtector? protector = null)
    {
        var ai = Legacy(settings.Ai, "legacy-analytics", "Analytics");
        var agent = Legacy(settings.Agent, "legacy-agent", "Agent");
        var shared = HasConnection(ai) && ai.Preset == agent.Preset &&
            AiAnalysisPolicy.Endpoint(ai.BaseUrl).Equals(AiAnalysisPolicy.Endpoint(agent.BaseUrl)) &&
            ai.DefaultModel == agent.DefaultModel && ai.Models.Length == agent.Models.Length &&
            ai.Models.All(m => agent.Models.Any(v => m.Id == v.Id && m.ReasoningEfforts.SequenceEqual(v.ReasoningEfforts))) &&
            settings.Ai.ThinkingMode == settings.Agent.ThinkingMode && settings.Ai.ReasoningEffort == settings.Agent.ReasoningEffort &&
            SameKey(ai.ApiKey, agent.ApiKey, protector);
        if (shared)
        {
            ai = ai with { Name = "Analytics / Agent" };
            agent = ai;
        }
        return new()
        {
            Providers = new[] { ai, agent }.Where(HasConnection).DistinctBy(p => p.Id).ToArray(),
            AnalyticsProviderId = HasConnection(ai) ? ai.Id : "", AnalyticsModel = ai.DefaultModel,
            AnalyticsReasoningEffort = LegacyEffort(settings.Ai), AgentProviderIds = HasConnection(agent) ? [agent.Id] : [],
            AgentDefaultProviderId = HasConnection(agent) ? agent.Id : "", AgentDefaultModel = agent.DefaultModel,
            AgentDefaultReasoningEffort = LegacyEffort(settings.Agent)
        };
    }

    private static bool SameKey(string left, string right, ISecretProtector? protector) =>
        left == right || left.Length > 0 && right.Length > 0 && protector is not null && protector.Unprotect(left) == protector.Unprotect(right);

    private static string LegacyEffort(AiSettings settings) => settings.Provider == "DeepSeek" && settings.ThinkingMode == "Disabled" ? "None" :
        Supports(settings.Provider, settings.ReasoningEffort) ? settings.ReasoningEffort : "Default";

    private static bool HasConnection(AiProviderInstance p) => p.Models.Length > 0 || p.ApiKey.Length > 0 ||
        p.BaseUrl != "https://api.openai.com/v1" || p.Preset != "OpenAI";

    public static void AcceptLegacyChanges(ServerSettings settings, AiSettings previous, bool agent)
    {
        var catalog = settings.ModelProviders;
        var current = agent ? settings.Agent : settings.Ai;
        if (catalog is null || current.Provider == previous.Provider && current.BaseUrl == previous.BaseUrl &&
            current.Model == previous.Model && current.ApiKey == previous.ApiKey && current.ReasoningEffort == previous.ReasoningEffort &&
            current.AvailableModels.SequenceEqual(previous.AvailableModels, StringComparer.Ordinal))
        {
            return;
        }
        var prefix = agent ? "legacy-agent" : "legacy-analytics";
        var selected = agent ? catalog.AgentDefaultProviderId : catalog.AnalyticsProviderId;
        var id = selected.StartsWith(prefix, StringComparison.Ordinal) ? selected : prefix;
        var suffix = 1;
        while (catalog.Providers.Any(p => p.Id == id) &&
               (id != selected || (agent ? catalog.AnalyticsProviderId == id : catalog.AgentProviderIds.Contains(id))))
        {
            id = $"{prefix}-{++suffix}";
        }
        var preserved = Legacy(current, id, agent ? "Agent" : "Analytics");
        var providers = catalog.Providers.Where(p => p.Id != preserved.Id).Append(preserved).ToArray();
        settings.ModelProviders = agent
            ? catalog with { Revision = checked(catalog.Revision + 1), Providers = providers, AgentProviderIds = catalog.AgentProviderIds.Append(preserved.Id).Distinct().ToArray(),
                AgentDefaultProviderId = preserved.Id, AgentDefaultModel = current.Model, AgentDefaultReasoningEffort = LegacyEffort(current) }
            : catalog with { Revision = checked(catalog.Revision + 1), Providers = providers, AnalyticsProviderId = preserved.Id, AnalyticsModel = current.Model,
                AnalyticsReasoningEffort = LegacyEffort(current) };
        current.ProviderId = preserved.Id;
    }

    public static AiProviderCatalog Redact(AiProviderCatalog catalog) => catalog with
    {
        Providers = catalog.Providers.Select(p => p with { HasApiKey = p.ApiKey.Length > 0, ApiKey = "", ClearApiKey = false }).ToArray()
    };

    public static AiProviderCatalog Save(ServerSettings settings, AiProviderCatalog draft, ISecretProtector protector)
    {
        var before = settings.ModelProviders ?? FromLegacy(settings, protector);
        if (before.Revision != draft.Revision)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID, 409);
        }
        if (draft.AnalyticsProviderId is null || draft.AgentDefaultProviderId is null || draft.Providers is null || draft.AgentProviderIds is null || draft.Providers.Length > 64 || draft.Providers.Any(p => p is null || p.DefaultModel is null || p.BaseUrl is null || p.ApiKey is null) ||
            !Unique(draft.Providers.Select(p => p.Id)) || !Unique(draft.AgentProviderIds) ||
            draft.AgentProviderIds.Any(id => !draft.Providers.Any(p => p.Id == id)))
        {
            throw Invalid();
        }
        var providers = draft.Providers.Select(p =>
        {
            var previous = before.Providers.FirstOrDefault(v => v.Id == p.Id);
            if (!ValidId(p.Id) || !ValidText(p.Name, 100) || p.Preset is not ("OpenAI" or "DeepSeek" or "Custom") ||
                p.Models is null || p.Models.Length > 128 || p.Models.Any(m => m is null) || !Unique(p.Models.Select(m => m.Id)) ||
                p.Models.Any(m => !ValidText(m.Id, 200) || m.ReasoningEfforts is null || m.ReasoningEfforts.Length == 0 ||
                    !Unique(m.ReasoningEfforts) || m.ReasoningEfforts.Any(e => !Supports(p.Preset, e))) ||
                p.DefaultModel.Length > 0 && !p.Models.Any(m => m.Id == p.DefaultModel))
            {
                throw Invalid();
            }
            var url = AiAnalysisPolicy.Endpoint(p.BaseUrl.Trim());
            if (p.ApiKey is { Length: > 8192 })
            {
                throw Invalid();
            }
            var key = p.ClearApiKey ? "" : !string.IsNullOrWhiteSpace(p.ApiKey) ? protector.Protect(p.ApiKey.Trim()) : previous?.ApiKey ?? "";
            if (key.Length > 0 && string.IsNullOrWhiteSpace(p.ApiKey) && previous is not null &&
                !AiAnalysisPolicy.Endpoint(previous.BaseUrl).Equals(url))
            {
                throw Invalid();
            }
            return p with { BaseUrl = p.BaseUrl.Trim().TrimEnd('/'), Name = p.Name.Trim(), ApiKey = key, HasApiKey = false, ClearApiKey = false };
        }).ToArray();
        if (draft.AnalyticsModel is null || draft.AgentDefaultModel is null || draft.AnalyticsReasoningEffort is null || draft.AgentDefaultReasoningEffort is null)
        {
            throw Invalid();
        }
        var result = draft with { Revision = checked(before.Revision + 1), Providers = providers };
        ValidateAssignment(result, false, settings.Ai.Enabled);
        ValidateAssignment(result, true, settings.Agent.Enabled);
        settings.ModelProviders = result;
        settings.Ai = Effective(settings, false);
        settings.Agent = Effective(settings, true);
        AiAnalysisPolicy.Validate(settings.Ai);
        AiAnalysisPolicy.Validate(settings.Agent);
        return result;
    }

    public static AiSettings Effective(ServerSettings settings, bool agent, string? providerId = null, string? model = null, string? effort = null)
    {
        var source = agent ? settings.Agent : settings.Ai;
        var catalog = settings.ModelProviders ?? FromLegacy(settings);
        var defaultId = agent ? catalog.AgentDefaultProviderId : catalog.AnalyticsProviderId;
        var id = providerId ?? defaultId;
        var result = source.Copy();
        if (string.IsNullOrEmpty(id) && !source.Enabled)
        {
            result.ApiKey = "";
            result.ProviderId = "";
            result.Model = "";
            result.ReasoningEffort = "Default";
            result.AvailableModels = [];
            return result;
        }
        var p = catalog.Providers.FirstOrDefault(v => v.Id == id);
        if (p is null || agent && !catalog.AgentProviderIds.Contains(id))
        {
            throw Invalid();
        }
        var configured = id == defaultId ? agent ? catalog.AgentDefaultModel : catalog.AnalyticsModel : "";
        var selected = model ?? (configured.Length > 0 ? configured : p.DefaultModel);
        var allowed = p.Models.FirstOrDefault(m => m.Id == selected);
        if (allowed is null && (result.Enabled || selected.Length > 0))
        {
            throw Invalid();
        }
        var preferred = id == defaultId && selected == (configured.Length > 0 ? configured : p.DefaultModel) ? agent ? catalog.AgentDefaultReasoningEffort : catalog.AnalyticsReasoningEffort : "Default";
        var strength = effort ?? (allowed?.ReasoningEfforts.Contains(preferred) == false ? allowed.ReasoningEfforts.First() : preferred);
        if (allowed is not null && !allowed.ReasoningEfforts.Contains(strength))
        {
            throw Invalid();
        }
        result.ProviderId = id;
        result.Provider = p.Preset;
        result.BaseUrl = p.BaseUrl;
        result.Model = selected;
        result.ApiKey = p.ApiKey;
        result.HasApiKey = false;
        result.ClearApiKey = false;
        result.AvailableModels = p.Models.Select(m => m.Id).ToArray();
        result.ReasoningEffort = strength;
        if (result.Provider == "DeepSeek" && strength != "Default")
        {
            result.ThinkingMode = strength == "None" ? "Disabled" : "Enabled";
        }
        return result;
    }

    internal static bool AllowsNonThinkingRecovery(ServerSettings settings, AiSettings model)
    {
        if (model is not { Provider: "DeepSeek", ThinkingMode: "Default", ReasoningEffort: "Default" })
        {
            return false;
        }
        var catalog = settings.ModelProviders ?? FromLegacy(settings);
        return catalog.AgentProviderIds.Contains(model.ProviderId) && catalog.Providers.Any(provider =>
            provider.Id == model.ProviderId && provider.Preset == model.Provider &&
            provider.Models.Any(entry => entry.Id == model.Model && entry.ReasoningEfforts.Contains("None")));
    }

    private static void ValidateAssignment(AiProviderCatalog catalog, bool agent, bool enabled)
    {
        var id = agent ? catalog.AgentDefaultProviderId : catalog.AnalyticsProviderId;
        var model = agent ? catalog.AgentDefaultModel : catalog.AnalyticsModel;
        var effort = agent ? catalog.AgentDefaultReasoningEffort : catalog.AnalyticsReasoningEffort;
        if (string.IsNullOrEmpty(id) && !enabled && string.IsNullOrEmpty(model))
        {
            return;
        }
        var provider = catalog.Providers.FirstOrDefault(p => p.Id == id);
        if (provider is null || agent && !catalog.AgentProviderIds.Contains(id))
        {
            throw Invalid();
        }
        if (string.IsNullOrEmpty(model) && string.IsNullOrEmpty(provider.DefaultModel) && !enabled)
        {
            return;
        }
        if (!provider.Models.Any(m => m.Id == (string.IsNullOrEmpty(model) ? provider.DefaultModel : model) && m.ReasoningEfforts.Contains(effort)))
        {
            throw Invalid();
        }
    }

    private static AiProviderInstance Legacy(AiSettings settings, string id, string name) => new()
    {
        Id = id, Name = name, Preset = settings.Provider, BaseUrl = settings.BaseUrl, ApiKey = settings.ApiKey, DefaultModel = settings.Model,
        Models = settings.AvailableModels.Prepend(settings.Model).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.Ordinal)
            .Select(m => new AiProviderModel { Id = m, ReasoningEfforts = LegacyEfforts(settings, m) }).ToArray()
    };

    private static string[] LegacyEfforts(AiSettings settings, string model)
    {
        string[] levels = settings.Provider switch
        {
            "DeepSeek" => ["Default", "None", "Low", "High", "Max"],
            "OpenAI" when model is "o1" or "o3" or "o3-mini" or "o4-mini" or "gpt-5" or "gpt-5-mini" or "gpt-5-nano" => ["Default", "Low", "Medium", "High"],
            _ => ["Default"]
        };
        return levels.Append(LegacyEffort(settings)).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static bool Supports(string preset, string effort) => preset switch
    {
        "DeepSeek" => effort is "Default" or "None" or "Low" or "High" or "Max",
        "OpenAI" => effort is "Default" or "None" or "Minimal" or "Low" or "Medium" or "High" or "XHigh",
        _ => effort is "Default" or "None" or "Minimal" or "Low" or "Medium" or "High" or "XHigh" or "Max"
    };
    private static bool Unique(IEnumerable<string> values) => values.Distinct(StringComparer.Ordinal).Count() == values.Count();
    private static bool ValidId(string id) => id is { Length: > 0 and <= 80 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool ValidText(string text, int length) => !string.IsNullOrWhiteSpace(text) && text.Length <= length && !text.Any(char.IsControl);
    private static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
}
