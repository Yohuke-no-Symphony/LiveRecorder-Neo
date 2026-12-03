using Yohuke.LiveRecorder.Analytics.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>管理员可调整的录制、媒体和注册设置。</summary>
public sealed class ServerSettings : Entity
{
    public ServerSettings()
    {
        Id = "server";
    }

    public string DefaultLanguage { get; set; } = Localization.SupportedLanguages.DEFAULT;
    public string PublicWebUrl { get; set; } = "";
    public string TranslationDanmuPattern { get; set; } = ".*?【.*?】";
    public string TimeZone { get; set; } = "Asia/Shanghai";
    public int Quality { get; set; } = 10000;
    public string? DefaultBilibiliAccountId { get; set; }
    public bool RecordDanmu { get; set; } = true;
    public long SegmentBytes { get; set; } = 4L * 1024 * 1024 * 1024;
    public int RecordingRetentionDays { get; set; }
    public int ClipRetentionDays { get; set; } = 30;
    public int TrashRetentionDays { get; set; } = 7;
    public int TaskLogRetentionDays { get; set; } = 7;
    public TaskLogRetentionChange? TaskLogRetentionPending { get; set; }
    public long CacheLimitBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public int CacheRetentionMinutes { get; set; } = 60;
    public long MinimumFreeBytes { get; set; } = 5L * 1024 * 1024 * 1024;
    public int MediaConcurrency { get; set; } = 1;
    public int PlaybackConcurrency { get; set; } = 2;
    public int MonitorIntervalSeconds { get; set; } = 30;
    public int SessionGraceMinutes { get; set; } = 10;
    public int StreamDisconnectTimeoutMinutes { get; set; } = 5;
    public bool RegistrationEnabled { get; set; }
    public PermissionSet DefaultUserPermissions { get; set; } = PermissionSet.MemberDefaults;
    public bool RegistrationApprovalRequired { get; set; } = true;
    public bool RegistrationInvitationRequired { get; set; } = true;
    public bool RegistrationEmailVerificationRequired { get; set; } = true;
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string FfprobePath { get; set; } = "ffprobe";
    public SmtpSettings Smtp { get; set; } = new();
    public AiProviderCatalog? ModelProviders { get; set; }
    public string AgentSystemPrompt { get; set; } = Domain.AgentSystemPrompt.DEFAULT;
    public AiSettings Ai { get; set; } = new();
    private AiSettings? agent;
    public AiSettings Agent { get => agent ??= Ai.Copy(); set => agent = value; }
    public BandwidthSettings Bandwidth { get; set; } = new();
    public TranscodingSettings Transcoding { get; set; } = new();
    public AudienceMedalSettings AudienceMedals { get; set; } = new();
    public PlatformCollectionSettings? DataCollection { get; set; }
    public OperationsAnalyticsDefaults OperationsAnalyticsDefaults { get; set; } = new();
    [System.Text.Json.Serialization.JsonPropertyName("oauthProviders")]
    public List<OAuthProviderSettings> OAuthProviders { get; set; } = [];

    /// <summary>读取新设置，旧数据库沿用原粉丝牌节点、账号与间隔。</summary>
    public PlatformCollectionSettings EffectiveDataCollection() => DataCollection ?? new PlatformCollectionSettings().WithLegacyMedals(AudienceMedals);
}
