<template>
  <div class="operations-section">
    <OperationsSummaryCards :cards="cards" class="operations-overview-metrics"/>
    <div class="settings-grid">
      <OperationsChartCard :title="t('operationsAnalytics.interactionTrend')"
                           :headers="[dateTitle, ...interactionSeries.map(series => series.name)]"
                           :option="interactionChart" :rows="interactionRows"/>
      <OperationsChartCard :title="t('operationsAnalytics.revenueTrend')"
                           :headers="[dateTitle, ...revenueSeries.map(series => series.name)]"
                           :option="revenueChart" :rows="revenueRows"/>
    </div>
    <ContentCard :title="t('operationsAnalytics.roomOverview')">
      <OperationsDataTable :label="t('operationsAnalytics.roomOverview')" :headers="roomHeaders" :rows="roomRows"/>
    </ContentCard>
    <OperationsMetricsBreakdown :metrics="report.totals"/>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsMetrics, OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsMetricsBreakdown from './OperationsMetricsBreakdown.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { buildOperationsInsights } from './operationsInsights'
import { formatShare, reportChartGrid, reportingDate, reportingDayScale, useReportChartStyle, type OperationsRoomIdentity } from './reportDisplay'

type Series = { name: string; key: keyof OperationsAnalyticsMetrics }
const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t, locale } = useI18n()
const { palette, axes, legend } = useReportChartStyle()
const dateTitle = computed(() => t('operationsAnalytics.date'))
const userTitle = computed(() => t('views.analytics.interactionUsers'))
const payingTitle = computed(() => t('views.analytics.payingUsers'))
const revenueTitle = computed(() => t('operationsAnalytics.observedRevenue'))
const multipleRooms = computed(() => props.report.query.roomIds.length > 1)
const insights = computed(() => buildOperationsInsights(props.report))
const cards = computed(() =>
{
  const totals = props.report.totals
  const { identifiedRevenue, multiRoomRevenue, peakInteractionDay, peakPayingDay } = insights.value
  return [
    { label: userTitle.value, value: formatNumber(totals.interactionUsers) },
    { label: revenueTitle.value, value: formatMoney(totals.observedAmount) },
    { label: payingTitle.value, value: formatNumber(totals.payingUsers) },
    {
      label: t('views.analytics.payingParticipation'), value: formatShare(totals.payingUsers, totals.interactionUsers),
      description: t('operationsAnalytics.insights.participationDescription'),
    },
    {
      label: t('operationsAnalytics.insights.revenuePerPayer'),
      value: totals.payingUsers ? formatMoney(identifiedRevenue / totals.payingUsers) : '—',
      description: t('operationsAnalytics.insights.revenuePerPayerDescription'),
    },
    {
      label: t('operationsAnalytics.insights.peakDailyUsers'),
      value: peakInteractionDay ? formatNumber(peakInteractionDay.metrics.interactionUsers) : '—',
      detail: peakInteractionDay ? reportingDate(peakInteractionDay.date, locale.value) : undefined,
    },
    {
      label: t('operationsAnalytics.insights.peakDailyPayers'),
      value: peakPayingDay ? formatNumber(peakPayingDay.metrics.payingUsers) : '—',
      detail: peakPayingDay ? reportingDate(peakPayingDay.date, locale.value) : undefined,
    },
    ...(multipleRooms.value ? [
      {
        label: t('operationsAnalytics.insights.multiRoomRevenueShare'), value: formatShare(multiRoomRevenue, totals.observedAmount),
        description: t('operationsAnalytics.insights.multiRoomRevenueShareDescription'),
      },
    ] : []),
  ]
})
const interactionSeries = computed<Series[]>(() => [
  { name: userTitle.value, key: 'interactionUsers' }, { name: payingTitle.value, key: 'payingUsers' },
])
const revenueSeries = computed<Series[]>(() => [
  { name: t('views.common.superChat'), key: 'superChatAmount' },
  { name: t('views.common.gifts'), key: 'giftAmount' },
  { name: t('views.common.guard'), key: 'guardAmount' },
])
const interactionRows = computed(() => trendRows(interactionSeries.value, formatNumber))
const revenueRows = computed(() => trendRows(revenueSeries.value, formatMoney))
const interactionChart = computed(() => trendChart(interactionSeries.value, false))
const revenueChart = computed(() => trendChart(revenueSeries.value, true))
const roomHeaders = computed(() => [
  t('operationsAnalytics.room'), userTitle.value,
  ...(multipleRooms.value ? [t('operationsAnalytics.totalShare')] : []),
  payingTitle.value, revenueTitle.value, t('views.analytics.ranking.superChatAmount'),
  t('views.analytics.ranking.giftAmount'), t('views.analytics.ranking.guardAmount'),
])
const roomRows = computed(() => [...props.report.rooms]
  .sort((left, right) => right.metrics.interactionUsers - left.metrics.interactionUsers || left.roomId.localeCompare(right.roomId))
  .map(({ roomId, metrics }) => [
    [props.roomIdentity(roomId)], formatNumber(metrics.interactionUsers),
    ...(multipleRooms.value ? [formatShare(metrics.interactionUsers, props.report.totals.interactionUsers)] : []),
    formatNumber(metrics.payingUsers), formatMoney(metrics.observedAmount), formatMoney(metrics.superChatAmount),
    formatMoney(metrics.giftAmount), formatMoney(metrics.guardAmount),
  ]))

function trendRows(series: Series[], format: (value: number) => string): string[][]
{
  return props.report.days.map(day => [reportingDate(day.date, locale.value), ...series.map(item => format(day.metrics[item.key]))])
}

function trendChart(series: Series[], money: boolean): EChartsCoreOption
{
  const axisLabels = axes.value
  const days = props.report.days
  const { timestamps: dates, axis: dayAxis } = reportingDayScale(days.map(day => day.date), locale.value)
  const format = money ? formatMoney : formatNumber
  return {
    useUTC: true, animation: false, color: palette.value,
    legend: legend.value,
    grid: reportChartGrid(),
    tooltip: analyticsChartTooltip<{ dataIndex: number; seriesIndex: number }[]>(events =>
    {
      const day = days[events[0]?.dataIndex ?? -1]
      if (!day) { return }
      return {
        title: reportingDate(day.date, locale.value),
        rows: events.flatMap(({ seriesIndex }) =>
        {
          const metric = series[seriesIndex]
          return metric ? [{ label: metric.name, value: format(day.metrics[metric.key]), color: palette.value[seriesIndex] }] : []
        }),
      }
    }, { trigger: 'axis' }),
    xAxis: {
      ...axisLabels, ...dayAxis, axisLabel: { ...axisLabels.axisLabel, ...dayAxis.axisLabel },
    },
    yAxis: {
      ...axisLabels, type: 'value', minInterval: money ? undefined : 1,
      axisLabel: { ...axisLabels.axisLabel, formatter: (value: number) => formatNumber(value, { notation: 'compact', maximumFractionDigits: 1 }) },
    },
    series: series.map(({ name, key }) => ({
      name, type: 'line', symbolSize: 6, showSymbol: dates.length <= 30,
      data: days.map((day, index) => [dates[index], day.metrics[key]]),
    })),
  }
}
</script>

<style scoped>
.operations-section {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
  container-type: inline-size;
}

.operations-overview-metrics {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

@container (min-width: 42rem) {
  .operations-overview-metrics {
    grid-template-columns: repeat(4, minmax(0, 1fr));
  }
}
</style>
