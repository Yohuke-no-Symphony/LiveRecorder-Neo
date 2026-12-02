<template>
  <OperationsChartCard :title="title" :description="description" :headers="headers" :rows="rows" :option="option">
    <template #controls>
      <v-select v-model="metric" :label="t('audienceMedals.chartMetric')" :items="options" density="compact" hide-details/>
    </template>
  </OperationsChartCard>
</template>
<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { MedalLevelGroup } from '@/models/audienceMedals'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { percent, reportChartGrid, useReportChartStyle } from './reportDisplay'

const props = defineProps<{ groups: MedalLevelGroup[]; title: string; description: string }>()
const { t } = useI18n()
const { axes, palette } = useReportChartStyle()
const metrics = ['payingRate', 'amountPerSample', 'interactionsPerSample', 'samples'] as const
type Metric = typeof metrics[number]
const metric = ref<Metric>('payingRate')
const options = computed(() => metrics.map(value => ({ value, title: t('audienceMedals.' + value) })))
const fields = ['level', 'samples', 'payingSamples', 'payingRate', 'observedAmount', 'amountPerSample', 'interactions', 'interactionsPerSample']
const headers = computed(() => fields.map(field => t('audienceMedals.' + field)))

function label(group: MedalLevelGroup): string
{
  return group.kind === 'Level' && group.fromLevel !== null
    ? t('audienceMedals.levelBand', { first: group.fromLevel, last: group.fromLevel + 9 })
    : t('audienceMedals.bands.' + group.kind)
}

function display(value: number | null, key: Metric): string
{
  if (value == null) { return '—' }
  if (key === 'payingRate') { return percent(value) }
  return key === 'amountPerSample' ? formatMoney(value) : formatNumber(value, { maximumFractionDigits: 2 })
}

const rows = computed(() => props.groups.map(group => [
  label(group), formatNumber(group.samples), formatNumber(group.payingSamples), display(group.payingRate, 'payingRate'),
  formatMoney(group.observedAmount), display(group.amountPerSample, 'amountPerSample'), formatNumber(group.interactions),
  display(group.interactionsPerSample, 'interactionsPerSample'),
]))
const option = computed<EChartsCoreOption>(() => {
  const key = metric.value
  return {
    animation: false, color: palette.value, grid: reportChartGrid(),
    tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events => {
      const row = rows.value[events[0]?.dataIndex ?? -1]
      return row && { title: row[0]!, rows: row.slice(1).map((value, index) => ({ label: headers.value[index + 1]!, value })) }
    }, { trigger: 'axis' }),
    xAxis: { ...axes.value, type: 'category', data: props.groups.map(label), axisLabel: { ...axes.value.axisLabel, hideOverlap: true } },
    yAxis: { ...axes.value, type: 'value', min: 0, axisLabel: { ...axes.value.axisLabel, formatter: (value: number) => display(value, key) } },
    series: [{ type: 'bar', barMaxWidth: 40, name: t('audienceMedals.' + key), data: props.groups.map(group => group[key]) }],
  }
})
</script>
