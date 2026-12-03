namespace Yohuke.LiveRecorder.Infrastructure.Storage;

/// <summary>一类档案集合在 MongoDB 中分配的数据与索引空间；无法读取时返回原因。</summary>
public sealed record ArchiveDatabaseUsage(string Category, bool Shared, long? StorageBytes, long? IndexBytes, string? UnavailableReason);
