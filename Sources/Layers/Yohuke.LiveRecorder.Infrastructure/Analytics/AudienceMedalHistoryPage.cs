namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>已知观众在指定时间范围内的分页历史。</summary>
public sealed record AudienceMedalHistoryPage(AudienceMedalHistoryItem[] Items, int Page, int PageSize, long Total,
    int? NextPage, string[] SourceSessionIds);
