namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentIdentityRow
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = "";
    public string SubjectId { get; init; } = "";
    public string Name { get; init; } = "";
    public string AccountUid { get; init; } = "";
    public string SortName { get; init; } = "";
    public string SourceId { get; init; } = "";
    public string Generation { get; init; } = "";
    public DateTime SeenAtUtc { get; set; }
    public DateTime IndexedAtUtc { get; init; }
    public string[] Terms { get; init; } = [];
}
