<template>
  <div class="operations-section">
    <OperationsSummaryCards :cards="cards"/>
    <OperationsChartCard :title="t('operationsAnalytics.overlap')"
                         :option="overlapChart" :height="overlapHeight" :headers="overlapHeaders" :rows="overlapRows" :text-columns="[1]"/>
    <div class="settings-grid">
      <OperationsChartCard v-for="distribution in distributions" :key="distribution.key"
                           :title="distribution.title" :headers="distribution.headers" :rows="distribution.rows" :option="distribution.option"/>
    </div>
    <ContentCard :title="t('operationsAnalytics.roomExclusive')">
      <OperationsDataTable :label="t('operationsAnalytics.roomExclusive')" :headers="exclusiveHeaders" :rows="exclusiveRows"/>
    </ContentCard>
    <OperationsRoomCombinations :report="report" :room-identity="roomIdentity" @stale="$emit('stale')"/>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsDistribution, OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsRoomCombinations from './OperationsRoomCombinations.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { chartRoomBadges, chartRoomTooltipTitle, formatShare, percent, roomOverlapCells, share, useReportChartStyle,
  type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
defineEmits<{ stale: [] }>()
const { t } = useI18n()
const { colors, palette, axes } = useReportChartStyle()
const total = computed(() => props.report.totals.interactionUsers)
const roomIds = computed(() => props.report.rooms.map(room => room.roomId))
const overlapCells = computed(() => roomOverlapCells(props.report))
const overlapHeight = computed(() => Math.max(280, Math.min(520, 72 + props.report.rooms.length * 44)))
const cards = computed(() => [
  { label: t('operationsAnalytics.exclusiveRate'), value: formatShare(props.report.exclusiveUsers, total.value) },
  { label: t('operationsAnalytics.exclusiveUsers'), value: `${formatNumber(props.report.exclusiveUsers)} / ${formatNumber(total.value)}` },
  { label: t('operationsAnalytics.multiRoomUsers'), value: formatNumber(total.value - props.report.exclusiveUsers) },
])
const overlapHeaders = computed(() => ['rowRoom', 'columnRoom', 'overlapUsers', 'rowUsers', 'rowShare'].map(key => t('operationsAnalytics.' + key)))
const overlapRows = computed(() => overlapCells.value.map(cell => [
  [props.roomIdentity(cell.roomId)], [props.roomIdentity(cell.otherRoomId)], formatNumber(cell.users),
  formatNumber(cell.rowUsers), formatShare(cell.users, cell.rowUsers),
]))
const overlapChart = computed<EChartsCoreOption>(() =>
{
  const ids = roomIds.value
  const cells = overlapCells.value
  const zoom = ids.length > 8
  const badges = chartRoomBadges(ids.map(id => [id, props.roomIdentity(id)]), colors.value['on-surface']!, colors.value['surface-variant']!)
  const axisLabel = { ...axes.value.axisLabel, hideOverlap: true, rich: badges.rich, formatter: (id: string) => badges.format(id, 6) ?? '' }
  return {
    animation: false,
    grid: { left: 8, right: zoom ? 35 : 8, top: 8, bottom: zoom ? 67 : 39, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' },
    tooltip: analyticsChartTooltip<{ dataIndex: number }>(event =>
    {
      const cell = cells[event.dataIndex]
      if (!cell) { return }
      return {
        title: [chartRoomTooltipTitle(props.roomIdentity(cell.roomId)), { text: '→' },
          chartRoomTooltipTitle(props.roomIdentity(cell.otherRoomId))],
        rows: [
          { label: t('operationsAnalytics.overlapUsers'), value: formatNumber(cell.users) },
          { label: t('operationsAnalytics.rowUsers'), value: formatNumber(cell.rowUsers) },
          { label: t('operationsAnalytics.rowShare'), value: formatShare(cell.users, cell.rowUsers) },
        ],
      }
    }),
    xAxis: { ...axes.value, type: 'category', data: ids, axisLabel: { ...axisLabel, rotate: ids.length > 3 ? 25 : 0 } },
    yAxis: { ...axes.value, type: 'category', inverse: true, data: ids, axisLabel },
    dataZoom: zoom ? [
      { type: 'slider', xAxisIndex: 0, startValue: 0, endValue: 7, filterMode: 'weakFilter', bottom: 38, height: 15, showDetail: false },
      { type: 'slider', yAxisIndex: 0, startValue: 0, endValue: 7, filterMode: 'weakFilter', right: 6, width: 14, showDetail: false },
    ] : undefined,
    visualMap: {
      type: 'continuous', min: 0, max: 1, dimension: 2, orient: 'horizontal', left: 'center', bottom: 3,
      itemWidth: 10, itemHeight: 95, calculable: false, text: ['100%', '0%'], textStyle: axes.value.axisLabel,
      inRange: { color: [colors.value['surface-variant'], colors.value.primary] },
    },
    series: [{
      type: 'heatmap',
      data: cells.map(cell => [cell.column, cell.row, cell.ratio ?? 0]),
      label: {
        show: ids.length <= 6, color: colors.value['on-surface'],
        formatter: (event: { dataIndex: number }) =>
        {
          const ratio = cells[event.dataIndex]?.ratio
          return ratio === undefined ? '—' : percent(ratio)
        },
      },
      itemStyle: { borderWidth: 1, borderColor: colors.value.surface },
    }],
  }
})
const distributions = computed(() => [
  distribution('roomDistribution', 'roomCount', props.report.roomDistribution, palette.value[0]!),
  distribution('streamerDistribution', 'streamerCount', props.report.streamerDistribution, palette.value[1]!),
])
const exclusiveHeaders = computed(() => [
  t('operationsAnalytics.room'), t('views.analytics.interactionUsers'), t('operationsAnalytics.exclusiveUsers'), t('operationsAnalytics.roomExclusive'),
])
const exclusiveRows = computed(() => props.report.rooms.map(room => [
  [props.roomIdentity(room.roomId)], formatNumber(room.metrics.interactionUsers), formatNumber(room.exclusiveUsers),
  formatShare(room.exclusiveUsers, room.metrics.interactionUsers),
]))

function distribution(key: string, countKey: string, bins: OperationsAnalyticsDistribution[], color: string)
{
  const numbers = [...bins].sort((left, right) => left.count - right.count)
  const option: EChartsCoreOption = {
    animation: false, color: [color],
    grid: { left: 8, right: 8, top: 15, bottom: 8, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' },
    tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
    {
      const bin = numbers[events[0]?.dataIndex ?? -1]
      if (!bin) { return }
      return {
        title: `${t('operationsAnalytics.' + countKey)} ${formatNumber(bin.count)}`,
        rows: [
          { label: t('operationsAnalytics.users'), value: formatNumber(bin.users), color },
          { label: t('operationsAnalytics.totalShare'), value: formatShare(bin.users, total.value) },
        ],
      }
    }, { trigger: 'axis' }),
    xAxis: { ...axes.value, type: 'category', data: numbers.map(bin => formatNumber(bin.count)) },
    yAxis: {
      ...axes.value, type: 'value', min: 0, max: 1, interval: .25,
      axisLabel: { ...axes.value.axisLabel, formatter: (value: number) => percent(value) },
    },
    series: [{
      name: t('operationsAnalytics.totalShare'), type: 'bar', barMaxWidth: 48,
      data: numbers.map(bin => share(bin.users, total.value) ?? 0),
    }],
  }
  return {
    key, title: t('operationsAnalytics.' + key), option,
    headers: [countKey, 'users', 'totalShare'].map(name => t('operationsAnalytics.' + name)),
    rows: numbers.map(bin => [formatNumber(bin.count), formatNumber(bin.users), formatShare(bin.users, total.value)]),
  }
}
</script>

<style scoped>
.operations-section {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}
</style>
