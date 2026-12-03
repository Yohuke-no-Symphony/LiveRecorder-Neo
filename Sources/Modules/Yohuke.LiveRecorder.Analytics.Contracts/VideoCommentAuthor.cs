namespace Yohuke.LiveRecorder.Analytics.Contracts;

/// <summary>从已归档评论中找到的用户及观测昵称。</summary>
public sealed record VideoCommentAuthor(string Uid, string Name);
