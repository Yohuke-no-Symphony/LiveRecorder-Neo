using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>管理页面的最近采集任务和全站请求冷却截止时间。</summary>
public sealed record AudienceMedalManagementStatus(List<AudienceMedalJob> Jobs, DateTime? CooldownUntilUtc);
