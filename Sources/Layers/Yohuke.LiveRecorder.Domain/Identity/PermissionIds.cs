namespace Yohuke.LiveRecorder.Domain;

/// <summary>持久化权限的稳定标识。</summary>
public static class PermissionIds
{
    public const string AGENT_USE = "agent.use";
    public const string VIEW_RECORDINGS = "recordings.view";
    public const string DOWNLOAD_RECORDINGS = "recordings.download";
    public const string CREATE_CLIPS = "clips.create";
    public const string MANAGE_CLIPS = "clips.manage";
    public const string UPLOAD_LIVE_MARKERS = "live-markers.upload";
    public const string MANAGE_LIVE_MARKERS = "live-markers.manage";
    public const string GENERATE_LIVE_MARKERS = "live-markers.generate";
    public const string MANAGE_RECORDINGS = "recordings.manage";
    public const string CONFIGURE_RECORDINGS = "recordings.configure";
    public const string VIEW_ANALYTICS = "analytics.view";
    public const string VIEW_OPERATIONS_ANALYTICS = "analytics.operations.view";
    public const string GENERATE_ANALYTICS = "analytics.generate";
    public const string PURGE_RECORDINGS = "recordings.purge";
    public const string VIEW_LIVE_ARCHIVES = "archives.live.view";
    public const string DOWNLOAD_LIVE_ARCHIVES = "archives.live.download";
    public const string PURGE_LIVE_ARCHIVES = "archives.live.purge";
    public const string VIEW_ARCHIVE_SNAPSHOTS = "archives.snapshots.view";
    public const string VIEW_ARCHIVE_SNAPSHOT_AUDIENCE = "archives.snapshots.audience.view";
    public const string MANAGE_ARCHIVE_COLLECTION = "archives.collect.manage";
}
