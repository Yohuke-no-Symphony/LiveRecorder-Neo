namespace Yohuke.LiveRecorder.Transcoding.Contracts;

/// <summary>Agent Worker 对冻结提示词的协议能力声明。</summary>
public static class AgentExecutionProtocol
{
    public const int FROZEN_PROMPTS_VERSION = 2;
    public const string VERSION_HEADER = "X-Agent-Execution-Version";
}
