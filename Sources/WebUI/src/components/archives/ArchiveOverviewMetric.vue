<template>
  <OperationsChartCard class="overview-metric" :title="title" :headers="[t('archives.overview.date'), title]" :rows="rows"
                       :height="140" :option="chart" :description="note">
    <template #summary><div class="stat-value mb-2">{{ display(value) }}</div></template>
    <template #empty><p class="text-body-2 text-medium-emphasis">{{ t('archiveData.empty') }}</p></template>
  </OperationsChartCard>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {EChartsCoreOption} from 'echarts/core'
import {analyticsChartTooltip} from '@/components/analytics/analyticsChartTooltip'
import OperationsChartCard from '@/components/operationsAnalytics/OperationsChartCard.vue'
import {reportingDate, useReportChartStyle} from '@/components/operationsAnalytics/reportDisplay'
import {formatDuration, formatNumber} from '@/utilities/format'

const props = defineProps<{
  title: string
  value?: number | null
  points: {date: string; value: number | null}[]
  duration?: boolean
  bars?: boolean
  note?: string
}>()
const {t, locale} = useI18n()
const {palette, axes} = useReportChartStyle()
function display(value?: number | null): string {
  if (value == null) { return '—' }
  return props.duration ? formatDuration(value, true) : formatNumber(value)
}
const rows = computed(() => props.points.some(point => point.value != null)
  ? props.points.map(point => [reportingDate(point.date, locale.value), display(point.value)]) : [])
const chart = computed<EChartsCoreOption>(() => ({
  animation: false,
  color: palette.value,
  grid: {left: 2, right: 8, top: 10, bottom: 0, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel'},
  tooltip: analyticsChartTooltip<{dataIndex: number}[]>(items => {
    const point = props.points[items[0]?.dataIndex ?? -1]
    return point && {title: reportingDate(point.date, locale.value), rows: [{label: props.title, value: display(point.value)}]}
  }, {trigger: 'axis'}),
  xAxis: {...axes.value, type: 'category', data: props.points.map(point => point.date),
    axisLabel: {...axes.value.axisLabel, hideOverlap: true, formatter: (date: string) => reportingDate(date, locale.value, true)}},
  yAxis: {...axes.value, type: 'value', scale: !props.bars, minInterval: props.duration ? 60000 : 1, splitNumber: 3,
    axisLabel: {...axes.value.axisLabel, formatter: (value: number) => props.duration
      ? formatDuration(value, true).slice(0, -3)
      : formatNumber(value)}},
  series: [{name: props.title, type: props.bars ? 'bar' : 'line', showSymbol: true, symbolSize: 4,
    connectNulls: false, barMaxWidth: 20, data: props.points.map(point => point.value)}],
}))
</script>

<style scoped>
.overview-metric :deep(.content-card-body) {
  padding-block-start: 0;
}
.stat-value {
  line-height: 1.2;
}
</style>
