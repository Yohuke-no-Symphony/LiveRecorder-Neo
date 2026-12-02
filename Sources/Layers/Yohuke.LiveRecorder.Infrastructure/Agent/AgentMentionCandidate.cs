using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed record AgentMentionCandidate(string Kind, string Id, string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StreamerName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? StartedAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? CreatedAtUtc = null);
