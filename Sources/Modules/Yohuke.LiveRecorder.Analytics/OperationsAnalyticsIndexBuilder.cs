using System.Globalization;
using Yohuke.LiveRecorder.Analytics.Contracts;
using Yohuke.LiveRecorder.Application.Library;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Infrastructure.Analytics;

/// <summary>从固定事件来源生成无正文的场次索引，保留可重聚合的互动和流水统计。</summary>
public sealed class OperationsAnalyticsIndexBuilder
{
    /// <summary>沿用录播事件去重与裁切口径，将事件记录在精确的 UTC 分钟内。</summary>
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

        var rows = new Dictionary<(DateTime Minute, string? UserId), OperationsAnalyticsIndexRow>();
        foreach (var interaction in accumulator.Interactions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (interaction.IsTranslation)
            {
                continue;
            }
            var occurred = start.AddMilliseconds(interaction.OffsetMs);
            var row = GetRow(rows, occurred, interaction.UserId);
            AddInteraction(row, interaction, occurred);
        }
        foreach (var money in accumulator.Money)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var occurred = start.AddMilliseconds(money.OffsetMs);
            var row = GetRow(rows, occurred, money.UserId);
            AddMoney(row, money, occurred);
        }
        foreach (var purchase in AnalyticsAccumulator.GuardPurchases(accumulator.Money))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var occurred = start.AddMilliseconds(purchase.OffsetMs);
            GetRow(rows, occurred, purchase.UserId).GuardQuantity += purchase.Quantity;
        }

        foreach (var row in rows.Values)
        {
            row.DanmuFacts?.Sort((left, right) => left.OffsetTicks.CompareTo(right.OffsetTicks));
        }
        return new()
        {
            SessionId = input.SessionId,
            RoomId = input.RoomId,
            StreamerId = input.StreamerId,
            TimeZone = input.TimeZone,
            Fingerprint = input.Fingerprint,
            StartedAtUtc = start,
            SourceCount = sources.Length,
            MissingSourceCount = sources.Count(source => !source.IsAvailable),
            CoverageGaps = accumulator.CoverageGaps,
            Rows = rows.Values.OrderBy(row => row.MinuteStartUtc).ThenBy(row => row.UserId, StringComparer.Ordinal).ToArray()
        };
    }

    private static bool IntersectsSession(OperationsAnalyticsSource source, double durationMs)
    {
        var from = Math.Max(0, Math.Max(source.FromMs, -source.OffsetMs));
        var to = Math.Min(source.ToMs ?? double.MaxValue, durationMs - source.OffsetMs);
        return to > from;
    }

    private static OperationsAnalyticsIndexRow GetRow(
        Dictionary<(DateTime Minute, string? UserId), OperationsAnalyticsIndexRow> rows, DateTime utc, string id)
    {
        var minute = new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        var uid = long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed.ToString(CultureInfo.InvariantCulture) : null;
        var key = (minute, uid);
        if (!rows.TryGetValue(key, out var row))
        {
            row = new() { MinuteStartUtc = minute, UserId = uid };
            rows.Add(key, row);
        }
        return row;
    }

    private static void AddInteraction(OperationsAnalyticsIndexRow row, AnalyticsInteractionObservation interaction, DateTime occurred)
    {
        row.FirstInteractionAtUtc = Earliest(row.FirstInteractionAtUtc, occurred);
        switch (interaction.Kind)
        {
            case "Danmu":
                row.DanmuCount++;
                var offsetTicks = (int)(occurred.Ticks % TimeSpan.TicksPerMinute);
                var fact = interaction.DanmuSource is { } source && source.ProjectedOffsetMs == interaction.OffsetMs
                    ? new OperationsAnalyticsDanmuFact(offsetTicks, source.Id, source.Sequence, source.SourceOffsetMs)
                    : new OperationsAnalyticsDanmuFact(offsetTicks);
                (row.DanmuFacts ??= []).Add(fact);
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

    private static DateTime Earliest(DateTime? current, DateTime value) =>
        current is { } recorded && recorded < value ? recorded : value;
}
