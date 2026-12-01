<template>
  <OperationsChartCard :title="title" :option="option" :headers="[title, users]" :rows="rows" :height="228"/>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsDistribution } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { reportChartGrid, useReportChartStyle } from './reportDisplay'

const props = defineProps<{ title: string; distribution: OperationsAnalyticsDistribution[] }>()
const { t } = useI18n()
const { axes, palette } = useReportChartStyle()
const bins = computed(() => [...props.distribution].sort((left, right) => left.count - right.count))
const users = computed(() => t('operationsAnalytics.users'))
const rows = computed(() => bins.value.map(bin => [formatNumber(bin.count), formatNumber(bin.users)]))
const option = computed<EChartsCoreOption>(() =>
{
  const zoom = bins.value.length > 12
  return {
    animation: false, color: [palette.value[0]], grid: { ...reportChartGrid(zoom ? 34 : 8), top: 12 },
    tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
    {
      const bin = bins.value[events[0]?.dataIndex ?? -1]
      return bin && {
        title: props.title + ' · ' + formatNumber(bin.count),
        rows: [{ label: users.value, value: formatNumber(bin.users) }],
      }
    }, { trigger: 'axis' }),
    xAxis: { ...axes.value, type: 'category', data: bins.value.map(bin => formatNumber(bin.count)) },
    yAxis: { ...axes.value, type: 'value', minInterval: 1 },
    dataZoom: zoom ? [{ type: 'slider', xAxisIndex: 0, endValue: 11, bottom: 6, height: 16,
      showDataShadow: false, showDetail: false, zoomLock: true }] : undefined,
    series: [{ name: users.value, type: 'bar', barMaxWidth: 40, data: bins.value.map(bin => bin.users) }],
  }
})
</script>
