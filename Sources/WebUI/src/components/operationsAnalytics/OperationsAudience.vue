<template>
  <div class="operations-section">
    <OperationsSummaryCards :cards="cards"/>
    <OperationsRoomOverlapChart :title="t('operationsAnalytics.overlap')" :room-ids="roomIds" :cells="wholeReportOverlap"
                                :room-identity="roomIdentity"/>
    <OperationsRoomOverlapChart v-if="report.activityInsights" :title="shortTitle"
                                :room-ids="roomIds" :cells="shortWindowOverlap" :room-identity="roomIdentity" short-window/>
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
import OperationsRoomOverlapChart from './OperationsRoomOverlapChart.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { formatShare, overlapCells, percent, roomOverlapCells, share, useReportChartStyle,
  type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
defineEmits<{ stale: [] }>()
const { t } = useI18n()
const { palette, axes } = useReportChartStyle()
const total = computed(() => props.report.totals.interactionUsers)
const roomIds = computed(() => props.report.rooms.map(room => room.roomId))
const wholeReportOverlap = computed(() => roomOverlapCells(props.report))
const shortTitle = computed(() => t('operationsAnalytics.activity.shortOverlap', {
  minutes: formatNumber(props.report.query.parameters?.crossRoomWindowMinutes ?? 5),
}))
const shortWindowOverlap = computed(() =>
{
  const activity = props.report.activityInsights
  const speakers = new Map(activity?.rooms.map(room => [room.roomId, room.speakingUsers]))
  return overlapCells(roomIds.value.map(roomId => ({ roomId, users: speakers.get(roomId) ?? 0 })),
    activity?.crossRoomOverlaps ?? [], false)
})
const cards = computed(() => [
  { label: t('operationsAnalytics.exclusiveRate'), value: formatShare(props.report.exclusiveUsers, total.value) },
  { label: t('operationsAnalytics.exclusiveUsers'), value: `${formatNumber(props.report.exclusiveUsers)} / ${formatNumber(total.value)}` },
  { label: t('operationsAnalytics.multiRoomUsers'), value: formatNumber(total.value - props.report.exclusiveUsers) },
])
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
