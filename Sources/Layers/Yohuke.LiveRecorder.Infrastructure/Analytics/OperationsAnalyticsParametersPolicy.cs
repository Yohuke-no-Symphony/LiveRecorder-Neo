using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>校验生成报表、预设和站点默认值共用的参数。</summary>
public static class OperationsAnalyticsParametersPolicy
{
    /// <summary>校验站点默认值并规范榜单初筛。</summary>
    public static OperationsAnalyticsDefaults NormalizeDefaults(OperationsAnalyticsDefaults? defaults)
    {
        if (defaults is null || defaults.RecentDays < 1)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return defaults with { Parameters = Normalize(defaults.Parameters) };
    }

    internal static OperationsAnalyticsParameters Normalize(OperationsAnalyticsParameters? parameters)
    {
        if (parameters is null || parameters.OperatingDayStartMinute is < 0 or >= 1440 ||
            parameters.CrossRoomWindowMinutes < 1 || parameters.ContinuousGapMinutes < 1 || parameters.RevisitDays < 1 ||
            parameters.PayingRoomCountLimit < 1 ||
            parameters.GroupDanmuSampleLimit is < 0 or > OperationsAnalyticsParameters.MAX_GROUP_DANMU_SAMPLES ||
            parameters.UserDanmuSampleLimit is < 0 or > OperationsAnalyticsParameters.MAX_USER_DANMU_SAMPLES ||
            parameters.InitialRanking is not { } ranking || !IsValidRanking(ranking))
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }

        var roomId = ranking.RoomId is { } id ? NormalizeRoomId(id) : null;
        return parameters with { InitialRanking = ranking with { Page = 1, RoomId = roomId } };
    }

    internal static bool IsValidRanking(OperationsAnalyticsRankingQuery ranking) =>
        ranking.RankBy is not null && OperationsAnalyticsRankings.Supports(ranking.RankBy) && ranking.Page >= 1 &&
        ranking.MaxRank is null or >= 1 && ranking.MinRevenue is null or >= 0 &&
        ranking.MinRevenueShare is null or (>= 0 and <= 1) && ranking.MinInteractions is null or >= 0;

    internal static string[] NormalizeRooms(IReadOnlyList<string>? roomIds)
    {
        if (roomIds is not { Count: > 0 })
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        var rooms = new SortedSet<long>();
        foreach (var id in roomIds)
        {
            rooms.Add(ReadRoomId(id));
        }
        return rooms.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray();
    }

    internal static string NormalizeUid(string? uid)
    {
        var text = uid?.Trim();
        if (text is null || !text.All(char.IsAsciiDigit) ||
            !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            throw new InfrastructureException(MessageCode.REQUEST_INVALID);
        }
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string NormalizeRoomId(string id) => ReadRoomId(id).ToString(CultureInfo.InvariantCulture);

    private static long ReadRoomId(string? id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var roomId) && roomId > 0
            ? roomId : throw new InfrastructureException(MessageCode.REQUEST_INVALID);
}
