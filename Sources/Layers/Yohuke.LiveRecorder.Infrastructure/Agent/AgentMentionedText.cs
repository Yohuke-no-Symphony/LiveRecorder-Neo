using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed record AgentMentionedText(string Text, string[] Permissions, string[] SessionIds, OperationsQuestionMention[] Mentions, string[] RawArchiveSessionIds);
