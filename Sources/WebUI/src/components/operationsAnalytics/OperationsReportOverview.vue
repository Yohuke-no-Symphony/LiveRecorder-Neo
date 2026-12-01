<template>
  <div class="operations-section">
    <OperationsSummaryCards :cards="cards" class="operations-overview-metrics"/>
    <OperationsDailyTrends :days="report.days"/>
    <ContentCard :title="t('operationsAnalytics.roomOverview')">
      <OperationsDataTable :label="t('operationsAnalytics.roomOverview')" :headers="roomHeaders" :rows="roomRows"/>
    </ContentCard>
    <OperationsMetricsBreakdown :metrics="report.totals"/>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsDailyTrends from './OperationsDailyTrends.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsMetricsBreakdown from './OperationsMetricsBreakdown.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { buildOperationsInsights } from './operationsInsights'
import { formatShare, reportingDate, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t, locale } = useI18n()
const userTitle = computed(() => t('views.analytics.interactionUsers'))
const payingTitle = computed(() => t('views.analytics.payingUsers'))
const revenueTitle = computed(() => t('operationsAnalytics.observedRevenue'))
const multipleRooms = computed(() => props.report.query.roomIds.length > 1)
const insights = computed(() => buildOperationsInsights(props.report))
const cards = computed(() =>
{
  const totals = props.report.totals
  const { identifiedRevenue, multiRoomRevenue, peakInteractionDay, peakPayingDay } = insights.value
  return [
    { label: userTitle.value, value: formatNumber(totals.interactionUsers) },
    { label: revenueTitle.value, value: formatMoney(totals.observedAmount) },
    { label: payingTitle.value, value: formatNumber(totals.payingUsers) },
    {
      label: t('views.analytics.payingParticipation'), value: formatShare(totals.payingUsers, totals.interactionUsers),
      description: t('operationsAnalytics.insights.participationDescription'),
    },
    {
      label: t('operationsAnalytics.insights.revenuePerPayer'),
      value: totals.payingUsers ? formatMoney(identifiedRevenue / totals.payingUsers) : '—',
      description: t('operationsAnalytics.insights.revenuePerPayerDescription'),
    },
    {
      label: t('operationsAnalytics.insights.peakDailyUsers'),
      value: peakInteractionDay ? formatNumber(peakInteractionDay.metrics.interactionUsers) : '—',
      detail: peakInteractionDay ? reportingDate(peakInteractionDay.date, locale.value) : undefined,
    },
    {
      label: t('operationsAnalytics.insights.peakDailyPayers'),
      value: peakPayingDay ? formatNumber(peakPayingDay.metrics.payingUsers) : '—',
      detail: peakPayingDay ? reportingDate(peakPayingDay.date, locale.value) : undefined,
    },
    ...(multipleRooms.value ? [
      {
        label: t('operationsAnalytics.insights.multiRoomRevenueShare'), value: formatShare(multiRoomRevenue, totals.observedAmount),
        description: t('operationsAnalytics.insights.multiRoomRevenueShareDescription'),
      },
    ] : []),
  ]
})
const roomHeaders = computed(() => [
  t('operationsAnalytics.room'), userTitle.value,
  ...(multipleRooms.value ? [t('operationsAnalytics.totalShare')] : []),
  payingTitle.value, revenueTitle.value, t('views.analytics.ranking.superChatAmount'),
  t('views.analytics.ranking.giftAmount'), t('views.analytics.ranking.guardAmount'),
])
const roomRows = computed(() => [...props.report.rooms]
  .sort((left, right) => right.metrics.interactionUsers - left.metrics.interactionUsers || left.roomId.localeCompare(right.roomId))
  .map(({ roomId, metrics }) => [
    [props.roomIdentity(roomId)], formatNumber(metrics.interactionUsers),
    ...(multipleRooms.value ? [formatShare(metrics.interactionUsers, props.report.totals.interactionUsers)] : []),
    formatNumber(metrics.payingUsers), formatMoney(metrics.observedAmount), formatMoney(metrics.superChatAmount),
    formatMoney(metrics.giftAmount), formatMoney(metrics.guardAmount),
  ]))

</script>

<style scoped>
.operations-section {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
  container-type: inline-size;
}

.operations-overview-metrics {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

@container (min-width: 42rem) {
  .operations-overview-metrics {
    grid-template-columns: repeat(4, minmax(0, 1fr));
  }
}
</style>
