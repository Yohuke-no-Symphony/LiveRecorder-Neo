using Microsoft.Extensions.DependencyInjection;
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
        services.AddSingleton(provider => new OperationsQuestionService(
            provider.GetRequiredService<IMongoContext>(), provider.GetRequiredService<IAppPaths>(),
            provider.GetRequiredService<ISettingsStore>(), provider.GetRequiredService<OperationsAnalyticsReportService>(),
            provider.GetRequiredService<OperationsAudienceArchiveReader>(), provider.GetRequiredService<OperationsAnalyticsRankingService>(),
            provider.GetRequiredService<TimeProvider>()));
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
