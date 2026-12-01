namespace Yohuke.LiveRecorder.Application.AI;

/// <summary>把 AI 已使用的房间代号关联到报表冻结的直播间。</summary>
public sealed record OperationsAiRoomAlias(string Alias, string RoomId);
