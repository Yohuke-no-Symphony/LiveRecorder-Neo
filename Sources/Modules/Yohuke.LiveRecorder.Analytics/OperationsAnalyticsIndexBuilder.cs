using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>从固定事件来源生成无正文的场次索引，保留可重聚合的互动和流水统计。</summary>
public sealed class OperationsAnalyticsIndexBuilder
{
    private const int HOURS_PER_DANMU_SAMPLE = 4;

    /// <summary>沿用录播事件去重与裁切口径，并按精确事件时间投影到服务器本地日期。</summary>
    public async Task<OperationsAnalyticsIndex> BuildAsync(OperationsAnalyticsInput input,
        Func<OperationsAnalyticsSource, CancellationToken, IAsyncEnumerable<RecordedEventEnvelope>> readSource,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(readSource);
        if (!double.IsFinite(input.DurationMs) || input.DurationMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(input.TimeZone);
        var start = DateTime.SpecifyKind(input.StartedAtUtc, DateTimeKind.Utc);
        var sources = input.Sources.Where(source => IntersectsSession(source, input.DurationMs)).ToArray();
        var projectionSources = sources.Where(source => source.IsAvailable && source.Length > 0).Select(source => new AnalyticsProjectionSource
        {
            OffsetMs = source.OffsetMs,
            FromMs = source.FromMs,
            ToMs = source.ToMs,
            EvidenceSourceId = source.Id,
            ReadAsync = token => readSource(source, token)
        }).ToArray();
        var accumulator = await new AnalyticsProjectionEngine().CollectOperationsAsync(projectionSources, new()
        {
            FixedEndMs = input.DurationMs,
            TranslationPattern = TranslationDanmuPattern.Create(input.TranslationPattern)
        }, cancellationToken);

        var rows = new Dictionary<(DateOnly Date, string? UserId), OperationsAnalyticsIndexRow>();
        foreach (var interaction in accumulator.Interactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (interaction.IsTranslation)
            {
                continue;
            }
            var occurred = start.AddMilliseconds(interaction.OffsetMs);
            var local = TimeZoneInfo.ConvertTimeFromUtc(occurred, zone);
            var row = GetRow(rows, local, interaction.UserId);
            AddInteraction(row, interaction, occurred, local.Hour);
            AddDanmuSample(row, interaction.DanmuSource, start, zone);
        }
        foreach (var money in accumulator.Money)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var occurred = start.AddMilliseconds(money.OffsetMs);
            var row = GetRow(rows, TimeZoneInfo.ConvertTimeFromUtc(occurred, zone), money.UserId);
            AddMoney(row, money, occurred);
        }
        foreach (var purchase in AnalyticsAccumulator.GuardPurchases(accumulator.Money))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var occurred = start.AddMilliseconds(purchase.OffsetMs);
            GetRow(rows, TimeZoneInfo.ConvertTimeFromUtc(occurred, zone), purchase.UserId).GuardQuantity += purchase.Quantity;
        }

        foreach (var row in rows.Values)
        {
            row.DanmuSamples.Sort((left, right) => left.OccurredAtUtc.CompareTo(right.OccurredAtUtc));
        }
        return new()
        {
            SessionId = input.SessionId,
            RoomId = input.RoomId,
            StreamerId = input.StreamerId,
            TimeZone = input.TimeZone,
            Fingerprint = input.Fingerprint,
            SourceCount = sources.Length,
            MissingSourceCount = sources.Count(source => !source.IsAvailable),
            CoverageGaps = accumulator.CoverageGaps,
            Rows = rows.Values.OrderBy(row => row.Date).ThenBy(row => row.UserId, StringComparer.Ordinal).ToArray()
        };
    }

    private static bool IntersectsSession(OperationsAnalyticsSource source, double durationMs)
    {
        var from = Math.Max(0, Math.Max(source.FromMs, -source.OffsetMs));
        var to = Math.Min(source.ToMs ?? double.MaxValue, durationMs - source.OffsetMs);
        return to > from;
    }

    private static OperationsAnalyticsIndexRow GetRow(
        Dictionary<(DateOnly Date, string? UserId), OperationsAnalyticsIndexRow> rows, DateTime localTime, string id)
    {
        var date = DateOnly.FromDateTime(localTime);
        var uid = long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed.ToString(CultureInfo.InvariantCulture) : null;
        var key = (date, uid);
        if (!rows.TryGetValue(key, out var row))
        {
            row = new() { Date = date, UserId = uid };
            rows.Add(key, row);
        }
        return row;
    }

    private static void AddInteraction(OperationsAnalyticsIndexRow row, AnalyticsInteractionObservation interaction,
        DateTime occurred, int hour)
    {
        row.FirstInteractionAtUtc = Earliest(row.FirstInteractionAtUtc, occurred);
        row.InteractionsByHour[hour] = row.InteractionsByHour.GetValueOrDefault(hour) + 1;
        switch (interaction.Kind)
        {
            case "Danmu":
                row.DanmuCount++;
                break;
            case "Gift":
                row.GiftCount++;
                break;
            case "SuperChat":
                row.SuperChatCount++;
                break;
            case "Guard":
                row.GuardCount++;
                break;
            case "RedPocket":
                row.RedPocketCount++;
                if (interaction.RedPocketAmount is { } amount)
                {
                    row.KnownRedPocketAmount += amount;
                }
                else
                {
                    row.UnknownRedPocketAmountCount++;
                }
                break;
        }
    }

    private static void AddMoney(OperationsAnalyticsIndexRow row, AnalyticsMoneyObservation money, DateTime occurred)
    {
        row.FirstInteractionAtUtc = Earliest(row.FirstInteractionAtUtc, occurred);
        row.GiftQuantity += money.GiftQuantity;
        row.UnknownGiftQuantity += money.UnknownGiftQuantity;
        if (money.UnknownAmount)
        {
            row.UnknownAmountCount++;
        }
        if (money.Unidentified && money.Category != AnalyticsMoneyCategory.NonMonetary)
        {
            row.UnidentifiedFinancialEvents++;
        }

        switch (money.Category)
        {
            case AnalyticsMoneyCategory.GoldGift:
                row.GoldGiftValue += money.Amount;
                break;
            case AnalyticsMoneyCategory.ProtocolPaid:
                row.ProtocolPaidAmount += money.Amount;
                if (money.Kind == "SuperChat")
                {
                    row.SuperChatAmount += money.Amount;
                }
                else if (money.Kind == "Guard")
                {
                    row.GuardAmount += money.Amount;
                }
                break;
            case AnalyticsMoneyCategory.Quote:
                row.QuotedAmount += money.Amount;
                return;
            default:
                return;
        }
        if (money.Amount > 0)
        {
            row.FirstRevenueAtUtc = Earliest(row.FirstRevenueAtUtc, occurred);
        }
    }

    private static void AddDanmuSample(OperationsAnalyticsIndexRow row, AnalyticsDanmuSource? source,
        DateTime start, TimeZoneInfo zone)
    {
        if (source is null)
        {
            return;
        }
        var occurred = start.AddMilliseconds(source.ProjectedOffsetMs);
        var local = TimeZoneInfo.ConvertTimeFromUtc(occurred, zone);
        if (DateOnly.FromDateTime(local) != row.Date)
        {
            return;
        }
        var period = local.Hour / HOURS_PER_DANMU_SAMPLE;
        var existing = row.DanmuSamples.FindIndex(sample => sample.LocalHour / HOURS_PER_DANMU_SAMPLE == period);
        var next = new OperationsAnalyticsDanmuSample(source.Id, source.Sequence, source.SourceOffsetMs, occurred, local.Hour);
        if (existing < 0)
        {
            row.DanmuSamples.Add(next);
        }
        else if (occurred < row.DanmuSamples[existing].OccurredAtUtc)
        {
            row.DanmuSamples[existing] = next;
        }
    }

    private static DateTime Earliest(DateTime? current, DateTime value) =>
        current is { } recorded && recorded < value ? recorded : value;
}
