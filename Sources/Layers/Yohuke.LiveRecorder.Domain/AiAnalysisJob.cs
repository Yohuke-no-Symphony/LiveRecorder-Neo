using Yohuke.LiveRecorder.AI.Contracts;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>具有独立租约、参考用量和增量结果的持久 AI 作业。</summary>
public sealed class AiAnalysisJob : Entity
{
    public bool InspectionEnabled { get; set; }
    public string SessionId { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public TaskProvenance Provenance { get; set; } = new();
    public string Purpose { get; set; } = AiJobPurposes.ANALYSIS;
    public string? OperationsReportId { get; set; }
    public string? OperationsClientTurnId { get; set; }
    public string? OperationsOriginalQuestion { get; set; }
    public OperationsQuestionInput? OperationsQuestion { get; set; }
    public OperationsQuestionMention[] OperationsMentions { get; set; } = [];
    public OperationsOriginalReply[] OperationsOriginalReplies { get; set; } = [];
    public OperationsQuestionUserAlias[] OperationsUserAliases { get; set; } = [];
    public string OperationsQuestionDraft { get; set; } = "";
    public List<OperationsQuestionActivity> OperationsQuestionActivities { get; set; } = [];
    public string? AudienceUid { get; set; }
    public AiAudiencePreferencesInput? AudienceInput { get; set; }
    public List<AiAudienceArchiveReceipt> AudienceArchiveReads { get; set; } = [];
    public List<AiAudienceEvidence> AudienceResultEvidence { get; set; } = [];
    public bool AudienceCoordinator { get; set; }
    public string? AudienceStopState { get; set; }
    public string? AudienceParentId { get; set; }
    public int AudiencePartIndex { get; set; }
    public string? AudienceReportArtifactSha256 { get; set; }
    public string? LiveMarkerFileId { get; set; }
    public bool PublicationStarted { get; set; }
    public string State { get; set; } = "Queued";
    public string? ActiveKey { get; set; }
    public string? AutomaticKey { get; set; }
    public AiInputManifest? Input { get; set; }
    public List<string> SourcePaths { get; set; } = [];
    public string? WorkerId { get; set; }
    public int Attempt { get; set; }
    public string? LeaseTokenHash { get; set; }
    public string? RecoveryPreviousLeaseTokenHash { get; set; }
    public long ExecutionRevision { get; set; }
    public long CheckpointSequence { get; set; }
    public string? CheckpointHash { get; set; }
    public bool ReportOnlyRecovery { get; set; }
    public bool UnsettledModelRequest { get; set; }
    public long UnsettledReservedTokens { get; set; }
    public DateTime? LastProgressAtUtc { get; set; }
    public List<WorkerStageSnapshot> Stages { get; set; } = [];
    public string Identity { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string? ProtectedProviderKey { get; set; }
    public string CredentialFingerprint { get; set; } = "";
    public AiSettings Settings { get; set; } = new();
    public AiAnalysisSnapshot Snapshot { get; set; } = new();
    public AiAnalysisResult Result { get; set; } = new();
    public AiAnalysisContextState Context { get; set; } = new();
    public int TokenBudget { get; set; }
    public long PromptTokens { get; set; }
    public long CompletionTokens { get; set; }
    public long EstimatedTokens { get; set; }
    public int ModelRequests { get; set; }
    public int RequestRetries { get; set; }
    public int ToolCalls { get; set; }
    public long ReservedTokens { get; set; }
    public bool RequestInFlight { get; set; }
    public bool CancelRequested { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string? ErrorCode { get; set; }
    public double Progress { get; set; }
}
