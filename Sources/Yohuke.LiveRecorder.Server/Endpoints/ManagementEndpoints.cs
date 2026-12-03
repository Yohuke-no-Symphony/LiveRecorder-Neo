using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.AI;
using Yohuke.LiveRecorder.Application.Auth;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Domain.Localization;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Yohuke.LiveRecorder.Infrastructure.Analytics;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Files;
using Yohuke.LiveRecorder.Infrastructure.Tasks;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;
using Yohuke.LiveRecorder.Server.Bandwidth;
using Yohuke.LiveRecorder.Server.Configuration;
using Yohuke.LiveRecorder.Server.Contracts;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Yohuke.LiveRecorder.Server.Endpoints;

/// <summary>配置管理与敏感字段写入保护。</summary>
public static class ManagementEndpoints
{
    /// <summary>注册仅管理员可访问的设置端点。</summary>
    public static IEndpointRouteBuilder MapManagementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/settings").RequireAuthorization(policy => policy.RequireRole("Admin"));
        admin.MapModelProviders();
        AgentPromptEndpoints.MapSettings(admin);
        admin.MapGet("",
            async (ISettingsStore settingsStore, CancellationToken ct) =>
                Results.Ok(Redact(await settingsStore.GetAsync(ct))));
        admin.MapGet("/paths",
            (IAppPaths paths, StartupConfigurationStore startupConfiguration) =>
                Results.Ok(GetPaths(paths, startupConfiguration)));
        admin.MapPut("/paths",
            async (SettingsPathsRequest request, IAppPaths paths, StartupConfigurationStore startupConfiguration,
                WebUiLocation webUi, CancellationToken ct) =>
            {
                startupConfiguration.ValidatePaths(request.DataDirectory, request.RecordsDirectory);
                webUi.EnsurePrivate(startupConfiguration.ResolveDataDirectory(request.DataDirectory));
                webUi.EnsurePrivate(startupConfiguration.ResolveRecordsDirectory(request.RecordsDirectory));
                await startupConfiguration.SaveAsync(request.DataDirectory, request.RecordsDirectory, ct);
                return Results.Ok(GetPaths(paths, startupConfiguration));
            });
        admin.MapPut("",
            async (JsonElement body, IOptions<HttpJsonOptions> jsonOptions, TaskLogRetentionSettingsService retentionSettings,
                ISecretProtector protector, AudienceMedalCollectionService collection, PlatformCollectionService platform,
                ISettingsStore settingsStore, CancellationToken ct) =>
            {
                var request = ReadSettingsRequest(body, jsonOptions.Value.SerializerOptions);
                request.PublicWebUrl = PublicWebUrlPolicy.Normalize(request.PublicWebUrl);
                Validate(request);
                var hasTaskLogRetention = body.EnumerateObject().Any(property => property.Name.Equals(nameof(ServerSettings.TaskLogRetentionDays), StringComparison.OrdinalIgnoreCase));
                var hasAudienceMedals = body.EnumerateObject().Any(property =>
                    property.Name.Equals(nameof(ServerSettings.AudienceMedals), StringComparison.OrdinalIgnoreCase));
                var hasDataCollection = body.EnumerateObject().Any(property =>
                    property.Name.Equals(nameof(ServerSettings.DataCollection), StringComparison.OrdinalIgnoreCase));
                if (hasDataCollection)
                {
                    var proposed = request.DataCollection ?? throw new InfrastructureException(MessageCode.REQUEST_INVALID);
                    await platform.ValidateSettingsAsync(proposed, (await settingsStore.GetAsync(ct)).EffectiveDataCollection(), ct);
                }
                else if (hasAudienceMedals)
                {
                    var current = (await settingsStore.GetAsync(ct)).AudienceMedals;
                    if (request.AudienceMedals.WorkerId != current.WorkerId)
                    {
                        await collection.ValidateWorkerAsync(request.AudienceMedals.WorkerId, ct);
                    }
                    if (request.AudienceMedals.AccountId != current.AccountId)
                    {
                        await collection.ValidateAccountAsync(request.AudienceMedals.AccountId, ct);
                    }
                }
                var hasOperationsDefaults = body.EnumerateObject().Any(property =>
                    property.Name.Equals(nameof(ServerSettings.OperationsAnalyticsDefaults), StringComparison.OrdinalIgnoreCase));
                var saved = await retentionSettings.UpdateAsync(previous =>
                {
                    if (!hasTaskLogRetention)
                    {
                        request.TaskLogRetentionDays = previous.TaskLogRetentionDays;
                    }
                    if (hasDataCollection)
                    {
                        request.AudienceMedals = request.DataCollection!.ToLegacyMedals();
                    }
                    else if (hasAudienceMedals)
                    {
                        request.DataCollection = previous.DataCollection?.WithLegacyMedals(request.AudienceMedals);
                    }
                    else
                    {
                        request.AudienceMedals = previous.AudienceMedals;
                        request.DataCollection = previous.DataCollection;
                    }
                    if (!hasOperationsDefaults)
                    {
                        request.OperationsAnalyticsDefaults = previous.OperationsAnalyticsDefaults;
                    }
                    request.DefaultBilibiliAccountId = previous.DefaultBilibiliAccountId;
                    request.AgentSystemPrompt = previous.AgentSystemPrompt;
                    request.ModelProviders = previous.ModelProviders;
                    request.Agent = body.EnumerateObject().Any(property => property.Name.Equals(nameof(ServerSettings.Agent), StringComparison.OrdinalIgnoreCase))
                        ? AiSettingsSecrets.Protect(request.Agent, previous.Agent, protector) : previous.Agent;
                    request.Ai = body.EnumerateObject().Any(property => property.Name.Equals(nameof(ServerSettings.Ai), StringComparison.OrdinalIgnoreCase))
                        ? AiSettingsSecrets.Protect(request.Ai, previous.Ai, protector) : previous.Ai;
                    AiProviderCatalogs.AcceptLegacyChanges(request, previous.Ai, false);
                    AiProviderCatalogs.AcceptLegacyChanges(request, previous.Agent, true);
                    request.Smtp.Password = string.IsNullOrEmpty(request.Smtp.Password)
                        ? previous.Smtp.Password
                        : protector.Protect(request.Smtp.Password);
                    foreach (var provider in request.OAuthProviders)
                    {
                        var original = previous.OAuthProviders.FirstOrDefault(x => x.Id == provider.Id);
                        provider.ClientSecret = string.IsNullOrEmpty(provider.ClientSecret)
                            ? original?.ClientSecret ?? ""
                            : protector.Protect(provider.ClientSecret);
                    }
                    return request;
                }, ct);
                return Results.Ok(Redact(saved));
            });
        admin.MapGet("/agent", async (ISettingsStore store, CancellationToken ct) =>
            Results.Ok(AiSettingsSecrets.Redact((await store.GetAsync(ct)).Agent)));
        admin.MapPut("/agent", async (AiSettings request, ISettingsStore store, ISecretProtector protector, CancellationToken ct) =>
        {
            AiAnalysisPolicy.Validate(request);
            var saved = await store.UpdateAsync(settings =>
            {
                var previous = settings.Agent;
                settings.Agent = AiSettingsSecrets.Protect(request, previous, protector);
                AiProviderCatalogs.AcceptLegacyChanges(settings, previous, true);
                return settings;
            }, ct);
            return Results.Ok(AiSettingsSecrets.Redact(saved.Agent));
        });
        admin.MapPost("/agent/test", async (AiSettings request, ISettingsStore store, ISecretProtector protector, IAiConnectionTester tester, CancellationToken ct) =>
            await TestAiAsync(request, (await store.GetAsync(ct)).Agent, protector, tester, ct));
        admin.MapPost("/ai/test", async (AiSettings request, ISettingsStore settingsStore, ISecretProtector protector, IAiConnectionTester tester, CancellationToken ct) =>
            await TestAiAsync(request, (await settingsStore.GetAsync(ct)).Ai, protector, tester, ct));
        return endpoints;
    }

    private static async Task<IResult> TestAiAsync(AiSettings request, AiSettings previous, ISecretProtector protector, IAiConnectionTester tester, CancellationToken ct)
    {
        AiAnalysisPolicy.Validate(request);
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw AiErrors.CreateException("AI_MODEL_REQUIRED");
        }
        var protectedSettings = AiSettingsSecrets.Protect(request, previous, protector);
        var key = string.IsNullOrEmpty(protectedSettings.ApiKey) ? "" : protector.Unprotect(protectedSettings.ApiKey);
        return Results.Ok(await tester.TestAsync(request, key, ct));
    }

    private static ServerSettings ReadSettingsRequest(JsonElement body, JsonSerializerOptions options)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var permissionFields = body.EnumerateObject()
            .Where(property => property.Name.Equals(nameof(ServerSettings.DefaultUserPermissions),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (permissionFields.Length != 1 || permissionFields[0].Value.ValueKind != JsonValueKind.Array)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        try
        {
            return body.Deserialize<ServerSettings>(options)
                   ?? throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        catch (JsonException)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
    }

    private static SettingsPathsResponse GetPaths(IAppPaths paths, StartupConfigurationStore startupConfiguration)
    {
        var configured = startupConfiguration.GetSnapshot();
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var records = configured.RecordsDirectory!;
        var restartRequired = !string.Equals(Path.TrimEndingDirectorySeparator(paths.DataDirectory),
                                  Path.TrimEndingDirectorySeparator(
                                      startupConfiguration.ResolveDataDirectory(configured.DataDirectory)), comparison)
                              || !string.Equals(Path.TrimEndingDirectorySeparator(paths.RecordsDirectory),
                                  Path.TrimEndingDirectorySeparator(
                                      startupConfiguration.ResolveRecordsDirectory(records)), comparison);
        return new(paths.DataDirectory, paths.RecordsDirectory, paths.CacheDirectory, startupConfiguration.ConfigFile,
            configured.DataDirectory, records, restartRequired) { ManagedByHost = startupConfiguration.PathsManagedByHost };
    }

    private static ServerSettings Redact(ServerSettings value)
    {
        var clone = JsonSerializer.Deserialize<ServerSettings>(JsonSerializer.Serialize(value, JsonFiles.Options),
            JsonFiles.Options)!;
        clone.ModelProviders = null;
        clone.DataCollection = value.EffectiveDataCollection();
        clone.Smtp.Password = "";
        clone.TaskLogRetentionPending = null;
        clone.Agent = AiSettingsSecrets.Redact(value.Agent);
        clone.Ai = AiSettingsSecrets.Redact(value.Ai);
        foreach (var provider in clone.OAuthProviders)
        {
            provider.ClientSecret = "";
        }

        return clone;
    }

    private static void Validate(ServerSettings settings)
    {
        try
        {
            TranscodingSettingsPolicy.Validate(settings.Transcoding);
        }
        catch (ArgumentException)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        if (settings.AudienceMedals is null || !settings.AudienceMedals.IsValid() || settings.DataCollection?.IsValid() == false)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        BandwidthSettingsPolicy.Validate(settings.Bandwidth);
        if (settings.Ai is null)
        {
            throw AiErrors.CreateException("AI_SETTINGS_INVALID");
        }
        AiAnalysisPolicy.Validate(settings.Ai);
        AiAnalysisPolicy.Validate(settings.Agent);
        settings.OperationsAnalyticsDefaults = OperationsAnalyticsParametersPolicy.NormalizeDefaults(settings.OperationsAnalyticsDefaults);
        TranslationDanmuPattern.Create(settings.TranslationDanmuPattern);

        if (settings.StreamDisconnectTimeoutMinutes is < 1 or > 1440)
        {
            throw new InfrastructureException(MessageCode.SETTINGS_INVALID);
        }

        if (!SupportedLanguages.IsSupported(settings.DefaultLanguage))
        {
            throw new InfrastructureException(MessageCode.LANGUAGE_UNSUPPORTED);
        }

        if (settings.DefaultUserPermissions is not null && !PermissionCatalog.IsValid(settings.DefaultUserPermissions))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        if (settings.Quality <= 0 || settings.SegmentBytes < 0 || settings.RecordingRetentionDays is < 0 or > 3650 ||
            settings.ClipRetentionDays is < 1 or > 3650 || settings.TrashRetentionDays is < 0 or > 3650 ||
            settings.TaskLogRetentionDays is < 0 or > 3650 ||
            settings.DefaultUserPermissions is null || settings.MediaConcurrency is < 1 or > 16 ||
            settings.PlaybackConcurrency is < 1 or > 32 || settings.MonitorIntervalSeconds is < 5 or > 600 ||
            settings.SessionGraceMinutes is < 0 or > 120 || settings.MinimumFreeBytes < 0 ||
            settings.CacheLimitBytes < 64 * 1024 * 1024 || settings.CacheRetentionMinutes < 1 ||
            string.IsNullOrWhiteSpace(settings.FfmpegPath) || string.IsNullOrWhiteSpace(settings.FfprobePath))
        {
            throw new InfrastructureException(MessageCode.SETTINGS_INVALID);
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            throw new InfrastructureException(MessageCode.SETTINGS_TIME_ZONE_INVALID);
        }

        if (settings.OAuthProviders.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
            settings.OAuthProviders.Count)
        {
            throw new InfrastructureException(MessageCode.SETTINGS_OAUTH_DUPLICATE_ID);
        }

        foreach (var provider in settings.OAuthProviders.Where(x => x.Enabled))
        {
            if (!Regex.IsMatch(provider.Id, "^[a-zA-Z0-9_-]{1,50}$") ||
                new[] { provider.AuthorizationEndpoint, provider.TokenEndpoint, provider.UserInfoEndpoint }.Any(x =>
                    !Uri.TryCreate(x, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback))))
            {
                throw new InfrastructureException(MessageCode.SETTINGS_OAUTH_ENDPOINT_INVALID);
            }
        }
    }
}
