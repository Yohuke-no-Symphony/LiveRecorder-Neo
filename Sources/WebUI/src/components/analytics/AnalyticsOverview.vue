<template>
  <div class="analytics-stats summary-grid mb-6">
    <v-card v-for="stat in stats" :key="stat.key" class="card-content" :data-stat="report ? stat.key : undefined">
      <div class="stat-heading d-flex align-center ga-2">
        <div class="stat-label">{{ stat.label }}</div>
        <v-tooltip v-if="stat.description" :text="stat.description" location="top">
          <template #activator="{ props: tooltipProps }">
            <v-btn v-bind="tooltipProps" icon="mdi-information-outline" size="x-small" variant="text"
                   :aria-label="stat.description"/>
          </template>
        </v-tooltip>
      </div>
      <div class="stat-value mt-3">
        <template v-if="report">{{ stat.value }}</template>
        <SkeletonBlock v-else width="min(3em, 80%)" height=".85em"/>
      </div>
    </v-card>
  </div>
  <div v-if="!report || report.online" class="d-flex flex-wrap ga-4 text-caption muted mb-6">
    <template v-if="report?.online">
      <span>{{ t('replay.coverage', { value: formatNumber(report.online.coverageRate, { style: 'percent', maximumFractionDigits: 1 }) }) }}</span>
      <span>{{ t('replay.observed', { duration: formatDuration(report.online.observedMs) }) }}</span>
    </template>
    <template v-else>
      <span class="coverage-placeholder"><SkeletonBlock width="7em"/></span>
      <span class="coverage-placeholder"><SkeletonBlock width="9em"/></span>
    </template>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {Analytics} from '@/models/media'
import {formatDuration, formatMoney, formatNumber} from '@/utilities/format'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'

const props = defineProps<{ report?: Analytics }>()
const {t} = useI18n()
const stats = computed(() => {
  const report = props.report
  return [
    {key: 'totalRevenue', label: t('views.analytics.observedTotal'), value: report && formatMoney(report.observedAmount)},
    {key: 'activeUsers', label: t('views.analytics.interactionUsers'), value: report && formatNumber(report.activeUsers)},
    {key: 'danmuCount', label: t('views.common.danmu'), value: report && formatNumber(report.danmuCount)},
    {key: 'giftQuantity', label: t('views.analytics.giftQuantity'), value: report && formatNumber(report.giftQuantity)},
    {
      key: 'payingUsers', label: t('views.analytics.payingUsers'), value: report && formatNumber(report.payingUsers),
      description: t('views.analytics.payingUsersExplanation'),
    },
    {
      key: 'payingParticipation', label: t('views.analytics.payingParticipation'),
      value: report && formatNumber(report.activeUsers > 0 ? report.payingUsers / report.activeUsers : 0, {style: 'percent', maximumFractionDigits: 1}),
      description: t('views.analytics.payingParticipationExplanation'),
    },
    {key: 'peakOnline', label: t('replay.peak'), value: report && onlineValue(report.online?.peak), description: t('replay.peakHelp')},
    {key: 'averageOnline', label: t('replay.average'), value: report && onlineValue(report.online?.average), description: t('replay.averageHelp')},
  ]
})

function onlineValue(value: number | null | undefined): string {
  return value == null ? t('replay.noData') : formatNumber(value, {maximumFractionDigits: 1})
}
</script>

<style scoped>
.stat-heading { min-height: 24px; }
.analytics-stats { grid-template-columns: repeat(4, minmax(0, 1fr)); }
.coverage-placeholder, .stat-value {
  display: flex;
  align-items: center;
  min-height: 1lh;
}
@media (max-width: 1200px) {
  .analytics-stats { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 600px) {
  .analytics-stats .stat-value { font-size: 1.5rem; }
}
</style>
