using Microsoft.Extensions.DependencyInjection;
using Yohuke.LiveRecorder.Infrastructure.Agent;
using Yohuke.LiveRecorder.Infrastructure.Library;
using Yohuke.LiveRecorder.Infrastructure.Jobs;
using Yohuke.LiveRecorder.Infrastructure.AI;
using Microsoft.Extensions.Logging;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Infrastructure.Configuration;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Tasks;
using Yohuke.LiveRecorder.Infrastructure.Transcoding;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>注册归档索引调度与远端执行服务。</summary>
public static class OperationsAnalyticsServiceCollectionExtensions
{
    /// <summary>启动实例就绪后的归档扫描，并向 Worker 接入提供索引作业。</summary>
    public static IServiceCollection AddOperationsAnalytics(this IServiceCollection services)
    {
        services.AddSingleton<OperationsAnalyticsArchiveCatalog>();
        services.AddSingleton<OperationsAudienceArchiveReader>();
        services.AddSingleton<OperationsAudienceSessionInspection>();
        services.AddSingleton<OperationsAnalyticsIndexStore>();
        services.AddSingleton<OperationsAnalyticsUserNames>();
        services.AddSingleton<OperationsAnalyticsPresetService>();
        services.AddSingleton(provider => new OperationsAnalyticsScheduler(
            provider.GetRequiredService<IMongoContext>(),
            provider.GetRequiredService<IAppPaths>(),
            provider.GetRequiredService<OperationsAnalyticsArchiveCatalog>(),
            provider.GetRequiredService<OperationsAnalyticsIndexStore>(),
            provider.GetRequiredService<TranscodeWorkerService>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new OperationsAnalyticsReportService(
            provider.GetRequiredService<IMongoContext>(),
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<OperationsAnalyticsArchiveCatalog>(),
            provider.GetRequiredService<OperationsAnalyticsScheduler>(),
            provider.GetRequiredService<OperationsAnalyticsIndexStore>(),
            provider.GetRequiredService<OperationsAnalyticsUserNames>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<OperationsAnalyticsReportService>>()));
        services.AddSingleton(provider => new OperationsAnalyticsHistoryService(
            provider.GetRequiredService<IMongoContext>(),
            provider.GetRequiredService<OperationsAnalyticsIndexStore>(),
            provider.GetRequiredService<IAppPaths>(),
            provider.GetRequiredService<ILogger<OperationsAnalyticsHistoryService>>()));
        services.AddSingleton(provider => new OperationsAnalyticsRankingService(
            provider.GetRequiredService<OperationsAnalyticsReportService>(),
            provider.GetRequiredService<OperationsAnalyticsIndexStore>(),
            provider.GetRequiredService<ILogger<OperationsAnalyticsRankingService>>()));
        services.AddSingleton<AgentArchiveStore>();
        services.AddSingleton<AgentAudienceDirectory>();
        services.AddSingleton<AgentIdentityChanges>();
        services.AddSingleton<AgentIdentityIndex>();
        services.AddSingleton<AgentIdentityIndexer>();
        services.AddHostedService<AgentIdentityBackfill>();
        services.AddSingleton(provider => new AgentDataTools(provider.GetRequiredService<IMongoContext>(), provider.GetRequiredService<AgentArchiveStore>(),
            provider.GetRequiredService<AgentAudienceDirectory>(), provider.GetRequiredService<OperationsAnalyticsReportService>(),
            provider.GetRequiredService<OperationsAnalyticsHistoryService>(), provider.GetRequiredService<AiAnalysisService>(),
            provider.GetRequiredService<MediaJobService>(), provider.GetRequiredService<AgentIdentityIndex>()));
        services.AddSingleton(provider => new OperationsAudiencePreferencesService(
            provider.GetRequiredService<IMongoContext>(),
            provider.GetRequiredService<IAppPaths>(),
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<OperationsAnalyticsReportService>(),
            provider.GetRequiredService<OperationsAnalyticsAiEvidenceBuilder>(),
            provider.GetRequiredService<OperationsAudienceArchiveReader>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<TaskEventLogStore>(),
            provider.GetRequiredService<OperationsAudienceSessionInspection>()));
        services.AddSingleton(provider => new OperationsAnalyticsExecutionService(
            provider.GetRequiredService<IMongoContext>(),
            provider.GetRequiredService<IAppPaths>(),
            provider.GetRequiredService<OperationsAnalyticsArchiveCatalog>(),
            provider.GetRequiredService<OperationsAnalyticsIndexStore>(),
            provider.GetRequiredService<OperationsAnalyticsReportService>(),
            provider.GetRequiredService<TranscodeWorkerService>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<OperationsAnalyticsAiEvidenceBuilder>();
        services.AddHostedService<OperationsAnalyticsReconciler>();
        return services;
    }
}
