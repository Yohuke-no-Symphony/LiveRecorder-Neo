using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>账号可读取的不可变文件版本。</summary>
public sealed class AgentArtifact : Entity
{
    public const int MAX_FILE_BYTES = 16 * 1024 * 1024;
    public const string HTML_CONTENT_TYPE = "text/html";

    /// <summary>按发布文件名解析支持的媒体类型。</summary>
    public static string? MediaTypeFor(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".html" => HTML_CONTENT_TYPE,
        ".png" => "image/png",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".py" or ".txt" or ".md" or ".log" => "text/plain",
        _ => null
    };

    [JsonIgnore] public string OwnerId { get; set; } = "";
    [JsonIgnore] public bool Imported { get; set; }
    public string TurnId { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    [JsonIgnore] public string Sha256 { get; set; } = "";
}
