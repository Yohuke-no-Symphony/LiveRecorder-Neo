using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentPromptPreferences
{
    public string Id { get; set; } = "";
    public List<AgentPromptPreset> Items { get; set; } = [];
    public string? LastPresetId { get; set; }
}
