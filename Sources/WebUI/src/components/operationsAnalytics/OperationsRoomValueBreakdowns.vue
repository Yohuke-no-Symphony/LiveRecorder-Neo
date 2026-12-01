<template>
  <OperationsChartCard v-for="view in views" :key="view.title" :title="view.title" :option="view.option"
                       :headers="view.headers" :rows="view.rows" :height="view.height"/>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsCohort, OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatMoney } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { buildOperationsInsights } from './operationsInsights'
import { chartRoomBadges, chartRoomTooltipTitle, formatShare, percent, reportChartGrid, share, useReportChartStyle,
  type DataRow, type OperationsRoomIdentity } from './reportDisplay'

interface BreakdownGroup
{
  roomId: string
  total: number
  values: number[]
}

interface BreakdownView
{
  title: string
  headers: string[]
  rows: DataRow[]
  height: number
  option?: EChartsCoreOption
}

const MAX_VISIBLE_ROOMS = 7
const REVENUE_COHORTS: OperationsAnalyticsCohort[] = ['SingleRoom', 'MultiRoom', 'Unidentified']
const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t } = useI18n()
const { axes, colors, legend, palette } = useReportChartStyle()
const insights = computed(() => buildOperationsInsights(props.report))

const views = computed(() =>
{
  const rooms = insights.value.rooms
  const revenue = breakdown(t('operationsAnalytics.insights.roomRevenueComposition'),
    REVENUE_COHORTS.map(cohort => t('operationsAnalytics.cohorts.' + cohort)), rooms.map(room => ({
      roomId: room.roomId, total: room.observedRevenue, values: REVENUE_COHORTS.map(cohort => room.revenueByCohort[cohort]),
    })))

  const { primary, info, warning } = colors.value
  const category = breakdown(t('operationsAnalytics.insights.roomCategoryComposition'),
    ['superChat', 'gifts', 'guard'].map(kind => t('views.common.' + kind)), props.report.rooms.map(({ roomId, metrics }) => ({
      roomId, total: metrics.observedAmount, values: [metrics.superChatAmount, metrics.giftAmount, metrics.guardAmount],
    })), [primary!, info!, warning!])
  return [category, revenue]
})

function breakdown(title: string, labels: string[], groups: BreakdownGroup[], seriesColors = palette.value): BreakdownView
{
  const totalLabel = t('operationsAnalytics.observedRevenue')
  const withShare = (value: number, total: number) => `${formatMoney(value)} · ${formatShare(value, total)}`
  const rows = groups.map(group => [[props.roomIdentity(group.roomId)], formatMoney(group.total),
    ...group.values.map(value => withShare(value, group.total))])
  const active = groups.filter(group => group.total > 0)
  const visible = Math.min(MAX_VISIBLE_ROOMS, active.length)
  const zoom = active.length > visible
  const view = { title, headers: [t('operationsAnalytics.room'), totalLabel, ...labels], rows, height: Math.max(164, 88 + visible * 35) }
  if (!visible) { return view }

  const paletteColors = colors.value
  const badges = chartRoomBadges(active.map(group => [group.roomId, props.roomIdentity(group.roomId)]),
    paletteColors['on-surface']!, paletteColors['surface-variant']!)
  return {
    ...view,
    option: {
      animation: false, color: seriesColors, legend: legend.value,
      grid: { ...reportChartGrid(12), left: 126, right: zoom ? 28 : 12 },
      tooltip: analyticsChartTooltip<{ dataIndex: number; seriesIndex: number }>(event =>
      {
        const group = active[event.dataIndex]
        if (!group) { return }
        return {
          title: [chartRoomTooltipTitle(props.roomIdentity(group.roomId))],
          rows: [
            { label: totalLabel, value: formatMoney(group.total) },
            ...labels.map((label, index) => ({ label, value: formatMoney(group.values[index]!),
              share: formatShare(group.values[index]!, group.total), color: seriesColors[index], emphasized: index === event.seriesIndex })),
          ],
        }
      }, { trigger: 'item' }),
      xAxis: { ...axes.value, type: 'value', min: 0, max: 1, interval: .25,
        axisLabel: { ...axes.value.axisLabel, formatter: percent, hideOverlap: true } },
      yAxis: { ...axes.value, type: 'category', inverse: true, data: active.map(group => group.roomId),
        axisTick: { show: false }, axisLabel: { ...axes.value.axisLabel, interval: 0, rich: badges.rich,
          formatter: (roomId: string) => badges.format(roomId, 7) ?? '' } },
      dataZoom: zoom ? [{ type: 'slider', yAxisIndex: 0, orient: 'vertical', right: 4, top: 42, bottom: 26, width: 12,
        startValue: 0, endValue: visible - 1, maxValueSpan: visible - 1, zoomLock: true,
        showDataShadow: false, showDetail: false, brushSelect: false }] : undefined,
      series: labels.map((name, index) => ({ name, type: 'bar', stack: 'total', barMaxWidth: 20,
        emphasis: { focus: 'self', blurScope: 'coordinateSystem' },
        data: active.map(group => share(group.values[index]!, group.total) ?? 0) })),
    },
  }
}
</script>
