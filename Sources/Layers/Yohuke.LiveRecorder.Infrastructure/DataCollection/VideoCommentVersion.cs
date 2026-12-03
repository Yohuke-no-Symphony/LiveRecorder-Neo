using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.DataCollection;

/// <summary>保存一次实际变化的评论观测，创建时间表示进入档案的时点。</summary>
internal sealed class VideoCommentVersion : Entity
{
    internal const string COLLECTION = "platform_video_comment_versions";

    public required ArchivedVideoComment Comment { get; init; }
}
