using System.Text.Json.Serialization;

namespace Yohuke.LiveRecorder.Server.Contracts;

/// <summary>主播独立于录像的采集状态更新。</summary>
public sealed record PlatformCollectionToggle([property: JsonRequired] bool Enabled);
