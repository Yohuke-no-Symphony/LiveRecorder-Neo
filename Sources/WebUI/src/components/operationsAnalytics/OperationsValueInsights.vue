<template>
  <div class="value-insights">
    <template v-if="insights">
      <OperationsRoomPaymentFlow :flows="insights.interactionToPayingRooms" :interaction-users="report.totals.interactionUsers"
                                 :paying-room-count-limit="report.query.parameters?.payingRoomCountLimit ?? insights.payingRoomCountLimit"/>
      <OperationsChartCard :title="label('paymentMethods')" :option="paymentChart" :headers="paymentHeaders" :rows="paymentRows"
                           :height="340" @width-change="compactPaymentAxis = $event < 480"/>
    </template>
    <ContentCard v-else :title="label('audiencePayments')">
      <v-progress-linear v-if="loading" indeterminate color="primary" :aria-label="label('audiencePayments')"/>
      <p v-else class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.noValues') }}</p>
    </ContentCard>
    <OperationsChartCard :title="label('hourlyDistribution')" :option="hourChart" :headers="hourHeaders" :rows="hourRows" :height="264">
      <template #suffix><span class="text-caption text-medium-emphasis">{{ report.timeZone }}</span></template>
    </OperationsChartCard>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import ContentCard from '@/components/common/ContentCard.vue'
import type { OperationsAnalyticsReport, OperationsAnalyticsRevenueKind, OperationsAnalyticsValueInsights } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsRoomPaymentFlow from './OperationsRoomPaymentFlow.vue'
import { formatShare, hourLabel, reportChartGrid, useReportChartStyle } from './reportDisplay'

const props = defineProps<{
  report: OperationsAnalyticsReport
  insights?: OperationsAnalyticsValueInsights | null
  loading?: boolean
}>()
const { t } = useI18n()
const { axes, palette } = useReportChartStyle()
const compactPaymentAxis = ref(true)
const label = (key: string) => t('operationsAnalytics.valueFlow.' + key)
const methodKeys: Record<OperationsAnalyticsRevenueKind, string> = { SuperChat: 'superChat', Gift: 'gifts', Guard: 'guard' }
const payments = computed(() => (props.insights?.paymentMethods ?? []).map(({ methods, users }) => ({
  methods: methods.map(method => t('views.common.' + methodKeys[method])),
  users,
})))
const paymentHeaders = computed(() => [label('paymentMethodCombination'), t('views.analytics.payingUsers'), label('payingUserShare')])
const paymentRows = computed(() => payments.value.map(({ methods, users }) => [
  methods.join(' + '), formatNumber(users), formatShare(users, props.report.totals.payingUsers),
]))
const paymentChart = computed<EChartsCoreOption>(() => ({
  animation: false, color: [palette.value[0]],
  grid: { ...reportChartGrid(), top: 10, bottom: 8 },
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const payment = payments.value[events[0]?.dataIndex ?? -1]
    if (!payment) { return }
    return {
      title: payment.methods.join(' + '),
      rows: [
        { label: t('views.analytics.payingUsers'), value: formatNumber(payment.users), color: palette.value[0] },
        { label: label('payingUserShare'), value: formatShare(payment.users, props.report.totals.payingUsers) },
      ],
    }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'value', minInterval: 1 },
  yAxis: {
    ...axes.value, type: 'category', inverse: true,
    data: payments.value.map(payment => payment.methods.join(compactPaymentAxis.value ? ' +\n' : ' + ')),
    axisLabel: { ...axes.value.axisLabel, interval: 0, fontSize: 11, lineHeight: 13 },
  },
  series: [{ type: 'bar', name: t('views.analytics.payingUsers'), barMaxWidth: 20, data: payments.value.map(payment => payment.users) }],
}))

const hours = computed(() => Array.from({ length: 24 }, (_, hour) => props.report.interactionsByHour?.[hour] ?? 0))
const hourNames = Array.from({ length: 24 }, (_, hour) => hourLabel(hour))
const interactionTotal = computed(() => hours.value.reduce((total, count) => total + count, 0))
const hourHeaders = computed(() => [t('operationsAnalytics.hour'), t('operationsAnalytics.interactionCount'), label('interactionShare')])
const hourRows = computed(() => hours.value.map((count, hour) => [
  hourNames[hour]!, formatNumber(count), formatShare(count, interactionTotal.value),
]))
const hourChart = computed<EChartsCoreOption>(() => ({
  animation: false, color: [palette.value[1]],
  grid: { ...reportChartGrid(), top: 12, bottom: 8 },
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const hour = events[0]?.dataIndex ?? -1
    const count = hours.value[hour]
    if (count === undefined) { return }
    return {
      title: hourNames[hour]!,
      rows: [
        { label: t('operationsAnalytics.interactionCount'), value: formatNumber(count), color: palette.value[1] },
        { label: label('interactionShare'), value: formatShare(count, interactionTotal.value) },
      ],
    }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'category', data: hourNames,
    axisLabel: { ...axes.value.axisLabel, interval: (index: number) => index % 4 === 0, hideOverlap: true } },
  yAxis: { ...axes.value, type: 'value', minInterval: 1 },
  series: [{ type: 'bar', name: t('operationsAnalytics.interactionCount'), barMaxWidth: 24, data: hours.value }],
}))
</script>

<style scoped>
.value-insights {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}
</style>
