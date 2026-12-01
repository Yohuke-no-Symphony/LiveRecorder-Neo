<template>
  <OperationsChartCard :title="title" :option="option" :height="height" :headers="headers" :rows="rows" :text-columns="[1]"/>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { chartRoomBadges, chartRoomTooltipTitle, formatShare, percent, useReportChartStyle,
  type OperationsRoomIdentity, type OverlapCell } from './reportDisplay'

const props = defineProps<{
  title: string
  roomIds: string[]
  cells: OverlapCell[]
  roomIdentity: (id: string) => OperationsRoomIdentity
  shortWindow?: boolean
}>()
const { t } = useI18n()
const { colors, axes } = useReportChartStyle()
const height = computed(() => Math.max(280, Math.min(520, 72 + props.roomIds.length * 44)))
const rowUsersLabel = computed(() => t(props.shortWindow ? 'operationsAnalytics.activity.rowSpeakingUsers' : 'operationsAnalytics.rowUsers'))
const shareLabel = computed(() => t(props.shortWindow ? 'operationsAnalytics.activity.speakingShare' : 'operationsAnalytics.rowShare'))
const overlapLabel = computed(() => t('operationsAnalytics.overlapUsers'))
const headers = computed(() => [t('operationsAnalytics.rowRoom'), t('operationsAnalytics.columnRoom'), overlapLabel.value,
  rowUsersLabel.value, shareLabel.value])
const rows = computed(() => props.cells.map(cell => [
  [props.roomIdentity(cell.roomId)], [props.roomIdentity(cell.otherRoomId)], formatNumber(cell.users),
  formatNumber(cell.rowUsers), formatShare(cell.users, cell.rowUsers),
]))
const option = computed<EChartsCoreOption>(() =>
{
  const ids = props.roomIds
  const cells = props.cells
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
          { label: overlapLabel.value, value: formatNumber(cell.users) },
          { label: rowUsersLabel.value, value: formatNumber(cell.rowUsers) },
          { label: shareLabel.value, value: formatShare(cell.users, cell.rowUsers) },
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
</script>
