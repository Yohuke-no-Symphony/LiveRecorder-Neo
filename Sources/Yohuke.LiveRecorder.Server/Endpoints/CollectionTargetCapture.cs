using MongoDB.Driver;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Persistence;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Server.Contracts;

namespace Yohuke.LiveRecorder.Server.Endpoints;

internal static class CollectionTargetCapture
{
    internal static async Task<IResult> UpdateAsync(string id, TargetCapturePatch request, IMongoContext context,
        ISettingsStore settings, RecordingOwnershipService ownership, CancellationToken ct)
    {
        if (request.Quality is <= 0 || request.SegmentBytes is < 0)
        {
            throw new InfrastructureException(MessageCode.LIBRARY_RECORDING_PARAMETERS_INVALID);
        }
        var streamers = context.Collection<Streamer>("streamers");
        var room = await streamers.Find(row => row.Id == id).Project(row => (long?)row.RoomId).FirstOrDefaultAsync(ct);
        if (room is null)
        {
            return Results.NotFound();
        }
        await using var roomLock = await ownership.LockTargetAsync(room.Value, ct);
        var target = await streamers.Find(row => row.Id == id).FirstOrDefaultAsync(ct);
        if (target is null)
        {
            return Results.NotFound();
        }
        var defaultLiveData = (await settings.GetAsync(ct)).RecordDanmu;
        var fields = Builders<Streamer>.Update;
        var updates = new List<UpdateDefinition<Streamer>>();
        if (request.VideoEnabled.HasValue || request.LiveDataEnabled.HasValue)
        {
            var current = target.GetLiveCapture(defaultLiveData);
            var video = request.VideoEnabled ?? current.Video;
            var liveData = request.LiveDataEnabled ?? current.LiveData;
            await ownership.RequireLiveCaptureChangeUnderLockAsync(target, video, liveData, defaultLiveData, ct);
            target.SetLiveCapture(video, liveData, request.LiveDataEnabled ?? target.RecordDanmu, defaultLiveData);
            updates.Add(fields.Set(row => row.Enabled, target.Enabled).Set(row => row.IsMonitored, target.IsMonitored)
                .Set(row => row.CaptureMode, target.CaptureMode).Set(row => row.RecordDanmu, target.RecordDanmu));
        }
        if (request.HasAccount)
        {
            updates.Add(fields.Set(row => row.AccountId, request.AccountId));
        }
        if (request.HasQuality)
        {
            updates.Add(fields.Set(row => row.Quality, request.Quality));
        }
        if (request.HasSegmentBytes)
        {
            updates.Add(fields.Set(row => row.SegmentBytes, request.SegmentBytes));
        }
        if (updates.Count > 0)
        {
            target = await streamers.FindOneAndUpdateAsync(row => row.Id == id, fields.Combine(updates),
                new FindOneAndUpdateOptions<Streamer> { ReturnDocument = ReturnDocument.After }, ct);
        }
        return Results.Ok(CollectionTargetResponse.From(target, defaultLiveData));
    }
}
