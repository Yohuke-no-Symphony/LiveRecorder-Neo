<template>
  <OperationsChartCard :title="label(crossRoom ? 'payByCrossRooms' : 'payByStickiness')" :headers="headers" :rows="rows"
                       :option="option" :height="height">
    <template #controls>
      <v-select v-model="metric" :items="metricOptions" :label="t('operationsAnalytics.rankings.metric')"
                density="compact" hide-details/>
    </template>
    <template v-if="crossRoom && windowMinutes !== undefined" #suffix>
      <span class="text-caption text-medium-emphasis">{{ label('durationMinutes', { minutes: formatNumber(windowMinutes) }) }}</span>
    </template>
  </OperationsChartCard>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsPaymentCohort } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { formatShare, percent, reportChartGrid, share, useReportChartStyle } from './reportDisplay'

const props = defineProps<{ cohorts: OperationsAnalyticsPaymentCohort[]; crossRoom?: boolean; windowMinutes?: number }>()
const { t } = useI18n()
const { axes, legend, palette } = useReportChartStyle()
const label = (key: string, args = {}) => t('operationsAnalytics.activity.' + key, args)
const methods = computed(() => [
  { key: 'superChat' as const, title: t('views.common.superChat'), color: palette.value[0] },
  { key: 'gift' as const, title: label('paidGift'), color: palette.value[1] },
  { key: 'guard' as const, title: t('views.common.guard'), color: palette.value[2] },
])
const metric = ref<'cohortPaymentRate' | 'revenuePerUser'>('cohortPaymentRate')
const metricOptions = computed(() => (['cohortPaymentRate', 'revenuePerUser'] as const).map(value => ({ value, title: label(value) })))
const rate = computed(() => metric.value === 'cohortPaymentRate')
const total = computed(() => t('operationsAnalytics.users'))
const payers = computed(() => t('views.analytics.payingUsers'))
const headers = computed(() => [label('cohort'), total.value, t('operationsAnalytics.category'), payers.value,
  label('cohortPaymentRate'), t('operationsAnalytics.observedRevenue'), label('revenuePerUser')])
const bins = computed(() => props.cohorts.map(cohort => ({
  cohort,
  name: props.crossRoom ? label('roomCohorts.' + cohort.key) : label('activeDayBand', { range: cohort.key }),
})))
const rows = computed(() => bins.value.flatMap(({ name, cohort }) => methods.value.map(({ key, title }) =>
{
  const { payingUsers, observedAmount } = cohort[key]
  return [
    name, formatNumber(cohort.users), title, formatNumber(payingUsers), formatShare(payingUsers, cohort.users),
    formatMoney(observedAmount), cohort.users ? formatMoney(observedAmount / cohort.users) : '—',
  ]
})))
const height = computed(() => 64 + 58 * Math.max(3, bins.value.length))
const option = computed<EChartsCoreOption>(() => ({
  animation: false, color: methods.value.map(method => method.color ?? ''), legend: legend.value, grid: reportChartGrid(),
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const bin = bins.value[events[0]?.dataIndex ?? -1]
    if (!bin) { return }
    return {
      title: bin.name,
      rows: [
        { label: total.value, value: formatNumber(bin.cohort.users), emphasized: true },
        ...methods.value.map(({ key, title, color }) =>
        {
          const { payingUsers, observedAmount } = bin.cohort[key]
          const formatted = rate.value ? formatShare(payingUsers, bin.cohort.users) :
            bin.cohort.users ? formatMoney(observedAmount / bin.cohort.users) : '—'
          return { label: title, value: formatted, color, share: formatNumber(payingUsers) + ' / ' + formatNumber(bin.cohort.users) }
        }),
      ],
    }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'value', min: 0, max: rate.value ? 1 : undefined,
    axisLabel: { ...axes.value.axisLabel, formatter: rate.value ? percent : (value: number) => formatMoney(value) } },
  yAxis: {
    ...axes.value, type: 'category', inverse: true, data: bins.value.map(bin => bin.name),
    axisLabel: { ...axes.value.axisLabel, interval: 0, width: 95, overflow: 'break', fontSize: 11, lineHeight: 13 },
  },
  series: methods.value.map(({ key, title }) => ({
    name: title, type: 'bar', barMaxWidth: 15, data: bins.value.map(({ cohort }) =>
      share(rate.value ? cohort[key].payingUsers : cohort[key].observedAmount, cohort.users) ?? null),
  })),
}))
</script>
