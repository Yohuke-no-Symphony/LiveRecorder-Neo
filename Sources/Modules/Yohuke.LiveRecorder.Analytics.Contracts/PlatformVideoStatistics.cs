namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>单个稿件的公开累计指标，投币数量与点赞、收藏分别保留。</summary>
public sealed record PlatformVideoStatistics(string Bvid, string Aid, string StreamerUid, long? ViewCount,
    long? LikeCount, long? CoinCount, long? FavoriteCount, long? CommentCount);
