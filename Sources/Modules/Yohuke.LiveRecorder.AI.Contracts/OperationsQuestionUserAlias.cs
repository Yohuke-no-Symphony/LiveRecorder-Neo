namespace Yohuke.LiveRecorder.AI.Contracts;

/// <summary>报表内的匿名观众代号及其回显身份。</summary>
public sealed record OperationsQuestionUserAlias(string Alias, string Uid, string Name);
