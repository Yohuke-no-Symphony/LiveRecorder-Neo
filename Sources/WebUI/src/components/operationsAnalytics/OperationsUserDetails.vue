<template>
  <div class="operations-user-details" :class="{ 'operations-user-details-compact': compact }">
    <OperationsSummaryCards :cards="summary" compact/>
    <OperationsSummaryCards v-if="activitySummary.length" :cards="activitySummary" compact/>
    <slot/>
    <OperationsGuardMembership v-if="canViewAudience" :memberships="detail.guardMemberships" :time-zone="report.timeZone" :room-identity="roomIdentity"/>
    <OperationsMedalHistory v-if="canViewAudience" :key="detail.uid" :uid="detail.uid" :time-zone="report.timeZone"/>
    <OperationsDataTable v-if="compact" :label="roomTitle" :headers="roomHeaders" :rows="roomRows"/>
    <ContentCard v-else :title="roomTitle">
      <OperationsDataTable :label="roomTitle" :headers="roomHeaders" :rows="roomRows"/>
    </ContentCard>
    <div class="settings-grid">
      <OperationsChartCard :title="t('operationsAnalytics.hourlyActivity')" :rows="hourRows" :option="hourChart" :headers="hourHeaders"/>
      <OperationsMetricsBreakdown :metrics="detail.metrics"/>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import ContentCard from '@/components/common/ContentCard.vue'
import type { OperationsAnalyticsReport, OperationsAnalyticsUserDetail } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsMetricsBreakdown from './OperationsMetricsBreakdown.vue'
import OperationsGuardMembership from './OperationsGuardMembership.vue'
import OperationsMedalHistory from './OperationsMedalHistory.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { formatShare, hourLabel, interactionCount, useReportChartStyle, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  report: OperationsAnalyticsReport
  detail: OperationsAnalyticsUserDetail
  roomIdentity: (id: string) => OperationsRoomIdentity
  compact?: boolean
}>()
const { t } = useI18n()
const auth = useAuthStore()
const canViewAudience = computed(() => auth.hasPermission(PERMISSIONS.viewArchiveSnapshots) && auth.hasPermission(PERMISSIONS.viewArchiveSnapshotAudience))
const { axes, palette } = useReportChartStyle()
const roomTitle = computed(() => t('operationsAnalytics.roomOverview'))
const summary = computed(() => [
  ...(!props.compact ? [{ label: t('operationsAnalytics.interactionCount'), value: formatNumber(interactionCount(props.detail.metrics)) }] : []),
  { label: t('operationsAnalytics.roomCount'), value: formatNumber(props.detail.rooms.length) },
  { label: t('operationsAnalytics.insights.payingRooms'), value: formatNumber(props.detail.rooms.filter(room => room.metrics.payingUsers > 0).length) },
  { label: t('operationsAnalytics.insights.highestRoomRevenue'),
    value: formatMoney(props.detail.rooms.reduce((highest, room) => Math.max(highest, room.metrics.observedAmount), 0)) },
  { label: t('operationsAnalytics.observedRevenue'), value: formatMoney(props.detail.metrics.observedAmount) },
])
const activitySummary = computed(() =>
{
  const activity = props.detail.activity
  if (!activity) { return [] }
  const label = (key: string, values = {}) => t('operationsAnalytics.activity.' + key, values)
  const revisitStatus = activity.revisitEligible ? activity.returned ? 'returned' : 'notReturned' : 'revisitUnavailable'
  const minutes = formatNumber(props.report.query.parameters?.crossRoomWindowMinutes ?? 5)
  return [
    { label: label('activeDays'), value: formatNumber(activity.activeDays) },
    { label: label('activeSessions'), value: formatNumber(activity.activeSessions) },
    { label: label('userRevisit', { days: formatNumber(props.report.query.parameters?.revisitDays ?? 7) }),
      value: activity.activeDays ? label(revisitStatus) : '—' },
    ...(props.report.query.roomIds.length > 1
      ? [{ label: label('shortOverlap', { minutes }), value: label(activity.hasShortRoomOverlap ? 'recorded' : 'unrecorded') }]
      : []),
    { label: label('segments'), value: formatNumber(activity.continuousSegments) },
    { label: label('longestSpan'), value: activity.continuousSegments
      ? label('durationMinutes', { minutes: formatNumber(activity.longestContinuousDurationMs / 60000, { maximumFractionDigits: 1 }) }) : '—' },
  ]
})
const roomHeaders = computed(() => [
  t('operationsAnalytics.room'), t('operationsAnalytics.observedRevenue'), t('operationsAnalytics.insights.userRevenueShare'),
  t('views.analytics.ranking.superChatAmount'), t('views.analytics.ranking.giftAmount'), t('views.analytics.ranking.guardAmount'),
  t('views.common.danmu'), t('views.common.superChat'), t('views.common.gifts'), t('views.common.guard'), t('views.common.redPocket'),
])
const roomRows = computed(() => props.detail.rooms.map(room => [
  [props.roomIdentity(room.roomId)], formatMoney(room.metrics.observedAmount),
  formatShare(room.metrics.observedAmount, props.detail.metrics.observedAmount),
  formatMoney(room.metrics.superChatAmount), formatMoney(room.metrics.giftAmount), formatMoney(room.metrics.guardAmount),
  formatNumber(room.metrics.danmuCount), formatNumber(room.metrics.superChatCount), formatNumber(room.metrics.giftCount),
  formatNumber(room.metrics.guardCount), formatNumber(room.metrics.redPocketCount),
]))
const interactionLabel = computed(() => t('operationsAnalytics.interactionCount'))
const hourHeaders = computed(() => [t('operationsAnalytics.hour'), interactionLabel.value])
const hours = computed(() => Object.keys(props.detail.interactionsByHour).length
  ? Array.from({ length: 24 }, (_, hour) => props.detail.interactionsByHour[hour] ?? 0) : [])
const hourRows = computed(() => hours.value.map((count, hour) => [hourLabel(hour), formatNumber(count)]))
const hourChart = computed<EChartsCoreOption>(() => ({
  animation: false, color: [palette.value[0]],
  grid: { left: 8, right: 8, top: 12, bottom: 8, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' },
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const hour = events[0]?.dataIndex ?? -1
    const count = hours.value[hour]
    if (count === undefined) { return }
    return { title: hourLabel(hour), rows: [{ label: interactionLabel.value, value: formatNumber(count), color: palette.value[0] }] }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'category', data: hours.value.map((_, hour) => hourLabel(hour)) },
  yAxis: { ...axes.value, type: 'value', minInterval: 1 },
  series: [{ type: 'bar', name: interactionLabel.value, barMaxWidth: 32, data: hours.value }],
}))
</script>

<style scoped>
.operations-user-details {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}

.operations-user-details-compact {
  gap: 12px;
}
</style>
