using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Server.Contracts;
using Yohuke.LiveRecorder.Infrastructure.AI;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class AiModelProviderEndpoints
{
    private static readonly HttpClient Discovery = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    internal static void MapModelProviders(this RouteGroupBuilder admin)
    {
        admin.MapGet("/ai-configuration", async (ISettingsStore store, CancellationToken ct) => Redact(await store.GetAsync(ct)));
        admin.MapPut("/ai-configuration", async (AiConfigurationRequest request, ISettingsStore store, ISecretProtector protector, CancellationToken ct) =>
            Redact(await store.UpdateAsync(settings => Apply(settings, request, protector), ct)));
        admin.MapPost("/ai-configuration/test/{role}", async (string role, AiConfigurationRequest request, ISettingsStore store,
            ISecretProtector protector, IAiConnectionTester analyticsTester, Yohuke.LiveRecorder.AI.OpenAiCompatibleChatClient client, CancellationToken ct) =>
        {
            var preview = Apply(await store.GetAsync(ct), request, protector);
            IAiConnectionTester tester = role switch
            {
                "agent" => new Yohuke.LiveRecorder.AI.AiConnectionTester(client),
                "analytics" => analyticsTester,
                _ => throw new InfrastructureException(MessageCode.REQUEST_INVALID)
            };
            var target = role == "agent" ? preview.Agent : preview.Ai;
            if (target.Model.Length == 0)
            {
                throw AiErrors.CreateException("AI_MODEL_REQUIRED");
            }
            var key = target.ApiKey.Length == 0 ? "" : protector.Unprotect(target.ApiKey);
            return await tester.TestAsync(AiSettingsSecrets.Redact(target), key, ct);
        });
        var api = admin.MapGroup("/model-providers");
        api.MapGet("", async (ISettingsStore store, CancellationToken ct) =>
        {
            var settings = await store.GetAsync(ct);
            return AiProviderCatalogs.Redact(settings.ModelProviders ?? AiProviderCatalogs.FromLegacy(settings));
        });
        api.MapPut("", async (AiProviderCatalog draft, ISettingsStore store, ISecretProtector protector, CancellationToken ct) =>
        {
            var saved = await store.UpdateAsync(settings =>
            {
                AiProviderCatalogs.Save(settings, draft, protector);
                return settings;
            }, ct);
            return AiProviderCatalogs.Redact(saved.ModelProviders!);
        });
        api.MapPost("/models", async (AiProviderInstance draft, ISettingsStore store, ISecretProtector protector, CancellationToken ct) =>
        {
            var settings = await store.GetAsync(ct);
            var stored = (settings.ModelProviders ?? AiProviderCatalogs.FromLegacy(settings)).Providers.FirstOrDefault(p => p.Id == draft.Id);
            var endpoint = AiAnalysisPolicy.Endpoint(draft.BaseUrl);
            if (draft.ApiKey is null or { Length: > 8192 })
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID);
            }
            var key = draft.ClearApiKey ? "" : draft.ApiKey.Trim();
            if (key.Length == 0 && !draft.ClearApiKey && stored is { ApiKey.Length: > 0 })
            {
                if (!endpoint.Equals(AiAnalysisPolicy.Endpoint(stored.BaseUrl)))
                {
                    throw new InfrastructureException(MessageCode.REQUEST_INVALID);
                }
                key = protector.Unprotect(stored.ApiKey);
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "../models"));
            if (key.Length > 0)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                using var response = await Discovery.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    throw AiErrors.CreateException($"AI_HTTP_{(int)response.StatusCode}", 502);
                }
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, limit.Token);
                var json = await response.Content.ReadFromJsonAsync<JsonObject>(limit.Token);
                if (json?["data"] is not JsonArray data)
                {
                    throw new InfrastructureException(MessageCode.REQUEST_INVALID, 502);
                }
                var models = data.Select(v => v?["id"]?.GetValue<string>()).OfType<string>().Where(v => v.Length is > 0 and <= 200 && !v.Any(char.IsControl))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(2048).ToArray();
                return new { models };
            }
            catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException ||
                error is OperationCanceledException && !ct.IsCancellationRequested)
            {
                throw new InfrastructureException(MessageCode.REQUEST_INVALID, 502);
            }
        });
    }

    private static AiConfigurationRequest Redact(ServerSettings value) => new(
        AiProviderCatalogs.Redact(value.ModelProviders ?? AiProviderCatalogs.FromLegacy(value)),
        AiSettingsSecrets.Redact(value.Ai), AiSettingsSecrets.Redact(value.Agent));

    private static ServerSettings Apply(ServerSettings settings, AiConfigurationRequest request, ISecretProtector protector)
    {
        if (request.Catalog is null || request.Agent is null || request.Analytics is null)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        settings.ModelProviders ??= AiProviderCatalogs.FromLegacy(settings);
        settings.Ai = Runtime(request.Analytics);
        settings.Agent = Runtime(request.Agent);
        AiProviderCatalogs.Save(settings, request.Catalog, protector);
        return settings;
    }

    private static AiSettings Runtime(AiSettings value) => new()
    {
        Enabled = value.Enabled, MaxConcurrentJobs = value.MaxConcurrentJobs, TokensPerHour = value.TokensPerHour,
        MinimumTokens = value.MinimumTokens, MaximumTokens = value.MaximumTokens, MaxOutputTokens = value.MaxOutputTokens,
        ContextTokenTarget = value.ContextTokenTarget, ContextWindowTokens = value.ContextWindowTokens,
        MaxModelRequests = value.MaxModelRequests, MaxToolCalls = value.MaxToolCalls, RequestTimeoutSeconds = value.RequestTimeoutSeconds,
        MaxRequestRetries = value.MaxRequestRetries, ThinkingMode = value.ThinkingMode
    };
}
