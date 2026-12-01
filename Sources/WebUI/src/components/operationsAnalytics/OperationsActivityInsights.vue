<template>
  <div class="operations-activity">
    <OperationsSummaryCards :cards="revisitCards"/>
    <div class="settings-grid">
      <OperationsActivityDistribution :title="label('activeDays')" :distribution="insights.activeDays"/>
      <OperationsActivityDistribution :title="label('activeSessions')" :distribution="insights.activeSessions"/>
    </div>
    <OperationsChartCard :title="label('continuity')" :description="label('gapHint', { minutes: gap })" :headers="headers"
                         :rows="rows" :option="option" :height="265"/>
    <OperationsRoomActivityComparison v-if="report.rooms.length > 1 && insights.rooms.length"
                                      :rooms="insights.rooms" :revisit-days="revisitDays" :room-identity="roomIdentity"/>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsActivityInsights, OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsActivityDistribution from './OperationsActivityDistribution.vue'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsRoomActivityComparison from './OperationsRoomActivityComparison.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { formatShare, reportChartGrid, useReportChartStyle, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  report: OperationsAnalyticsReport
  insights: OperationsAnalyticsActivityInsights
  roomIdentity: (id: string) => OperationsRoomIdentity
}>()
const { t } = useI18n()
const { axes, palette, legend } = useReportChartStyle()
const label = (key: string, args = {}) => t('operationsAnalytics.activity.' + key, args)
const gap = computed(() => formatNumber(props.report.query.parameters?.continuousGapMinutes ?? 30))
const revisitDays = computed(() => props.report.query.parameters?.revisitDays ?? 7)
const revisitCards = computed(() =>
{
  const { eligibleUsers, returningUsers } = props.insights.revisit
  const days = formatNumber(revisitDays.value)
  const { missingSessions, failedSessions, missingSourceCount, coverageGaps, pendingSessions } = props.report.coverage
  const partial = missingSessions + failedSessions + missingSourceCount + coverageGaps + pendingSessions > 0
  return [
    { label: label('revisitRate', { days }), value: formatShare(returningUsers, eligibleUsers),
      description: label('revisitDescription', { days }), detail: partial ? label('partial') : undefined },
    { label: label('returningUsers'), value: formatNumber(returningUsers) },
    { label: label('eligibleUsers'), value: formatNumber(eligibleUsers) },
  ]
})
const segments = computed(() => label('segments'))
const users = computed(() => t('operationsAnalytics.users'))
const headers = computed(() => [label('continuousSpan'), segments.value, users.value])
const bins = computed(() => props.insights.continuous.map(bin => ({
  ...bin,
  label: bin.maxMinutes == null
    ? label('durationFrom', { from: formatNumber(bin.minMinutes) })
    : label('durationBetween', { from: formatNumber(bin.minMinutes), to: formatNumber(bin.maxMinutes) }),
})))
const rows = computed(() => bins.value.map(bin => [bin.label, formatNumber(bin.segments), formatNumber(bin.users)]))
const option = computed<EChartsCoreOption>(() => ({
  animation: false, color: palette.value, legend: legend.value, grid: reportChartGrid(),
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const bin = bins.value[events[0]?.dataIndex ?? -1]
    return bin && { title: bin.label, rows: [
      { label: segments.value, value: formatNumber(bin.segments), color: palette.value[0] },
      { label: users.value, value: formatNumber(bin.users), color: palette.value[1] },
    ] }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'category', data: bins.value.map(bin => bin.label),
    axisLabel: { ...axes.value.axisLabel, hideOverlap: true } },
  yAxis: { ...axes.value, type: 'value', minInterval: 1 },
  series: [
    { name: segments.value, type: 'bar', barMaxWidth: 35, data: bins.value.map(bin => bin.segments) },
    { name: users.value, type: 'bar', barMaxWidth: 35, data: bins.value.map(bin => bin.users) },
  ],
}))
</script>

<style scoped>
.operations-activity {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}
</style>
