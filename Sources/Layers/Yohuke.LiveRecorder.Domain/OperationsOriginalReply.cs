using Yohuke.LiveRecorder.AI.Contracts;

namespace Yohuke.LiveRecorder.Domain;

/// <summary>原始澄清答复及其选择的身份，供回显和重试核对。</summary>
public sealed record OperationsOriginalReply(string ClientReplyId, string Text, OperationsQuestionMention[] Mentions, int? OptionIndex = null);
