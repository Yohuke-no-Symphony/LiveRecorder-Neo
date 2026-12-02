using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>账号可读取的不可变文件版本。</summary>
public sealed class AgentArtifact : Entity
{
    [JsonIgnore] public string OwnerId { get; set; } = "";
    [JsonIgnore] public bool Imported { get; set; }
    public string TurnId { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    [JsonIgnore] public string Sha256 { get; set; } = "";
}
