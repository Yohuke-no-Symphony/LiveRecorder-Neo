using MongoDB.Driver;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>管理当前账号的报表预设，并从报表历史读取上次使用的条件。</summary>
public sealed class OperationsAnalyticsPresetService(IMongoContext context, OperationsAnalyticsReportService reports, TimeProvider timeProvider)
{
    private IMongoCollection<OperationsAnalyticsPresetEntry> Presets =>
        context.Collection<OperationsAnalyticsPresetEntry>(OperationsAnalyticsPresetEntry.COLLECTION);

    /// <summary>列出当前账号的预设和最近一次直播间报表请求。</summary>
    public async Task<OperationsAnalyticsPresetsResponse> ReadAsync(string ownerId, CancellationToken cancellationToken)
    {
        var presets = Presets.Find(value => value.OwnerId == ownerId).SortBy(value => value.Name).ThenBy(value => value.Id)
            .ToListAsync(cancellationToken);
        var lastUsed = reports.ReadLastRoomQueryAsync(ownerId, cancellationToken);
        await Task.WhenAll(presets, lastUsed);
        return new((await presets).Select(Response).ToArray(), await lastUsed);
    }

    /// <summary>为当前账号创建预设。</summary>
    public async Task<OperationsAnalyticsPreset> CreateAsync(string ownerId, OperationsAnalyticsPresetRequest request, CancellationToken cancellationToken)
    {
        var (name, rooms, parameters) = await ValidateAsync(request, cancellationToken);
        var entry = new OperationsAnalyticsPresetEntry
        {
            OwnerId = ownerId, Name = name, RoomIds = rooms, Parameters = parameters, CreatedAtUtc = timeProvider.GetUtcNow().UtcDateTime
        };
        await Presets.InsertOneAsync(entry, cancellationToken: cancellationToken);
        return Response(entry);
    }

    /// <summary>更新当前账号拥有的预设。</summary>
    public async Task<OperationsAnalyticsPreset> UpdateAsync(string ownerId, string id, OperationsAnalyticsPresetRequest request,
        CancellationToken cancellationToken)
    {
        var (name, rooms, parameters) = await ValidateAsync(request, cancellationToken);
        var update = Builders<OperationsAnalyticsPresetEntry>.Update.Set(value => value.Name, name)
            .Set(value => value.RoomIds, rooms).Set(value => value.Parameters, parameters);
        var saved = await Presets.FindOneAndUpdateAsync(value => value.OwnerId == ownerId && value.Id == id, update,
            new FindOneAndUpdateOptions<OperationsAnalyticsPresetEntry> { ReturnDocument = ReturnDocument.After }, cancellationToken)
            ?? throw new InfrastructureException(MessageCode.OPERATIONS_ANALYTICS_PRESET_NOT_FOUND, 404);
        return Response(saved);
    }

    /// <summary>删除当前账号拥有的预设，重复请求安全返回。</summary>
    public async Task DeleteAsync(string ownerId, string id, CancellationToken cancellationToken)
    {
        await Presets.DeleteOneAsync(value => value.OwnerId == ownerId && value.Id == id, cancellationToken);
    }

    private async Task<(string Name, string[] Rooms, OperationsAnalyticsParameters Parameters)> ValidateAsync(
        OperationsAnalyticsPresetRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        if (name is null or { Length: 0 or > 80 })
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var rooms = OperationsAnalyticsParametersPolicy.NormalizeRooms(request.RoomIds);
        var parameters = OperationsAnalyticsParametersPolicy.Normalize(request.Parameters);
        var (catalog, _) = await reports.ReadRoomsAsync(cancellationToken);
        var available = catalog.Select(room => room.Id).ToHashSet(StringComparer.Ordinal);
        if (rooms.Any(id => !available.Contains(id)) ||
            parameters.InitialRanking.RoomId is { } roomId && !rooms.Contains(roomId, StringComparer.Ordinal))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return (name, rooms, parameters);
    }

    private static OperationsAnalyticsPreset Response(OperationsAnalyticsPresetEntry entry) =>
        new(entry.Id, entry.Name, entry.RoomIds, entry.Parameters);
}
