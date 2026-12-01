<template>
  <ContentCard :title="t('operationsAnalytics.coverage.title')">
    <div v-if="scope || status.status !== 'Completed'" class="operations-coverage-context">
      <span v-if="status.status !== 'Completed'" role="status" data-report-state class="text-body-2"
            :class="{ 'text-warning': status.status === 'Partial' || status.status === 'Stale', 'text-error': status.status === 'Failed' }">
        {{ stateLabel }}
      </span>
      <span v-if="scope" class="operations-coverage-range text-body-2 text-medium-emphasis">
        {{ dateRange }}
      </span>
      <span v-if="scope?.uid && !status.report" class="text-body-2 text-medium-emphasis">
        {{ t('operationsAnalytics.uid') }} {{ scope.uid }}
      </span>
      <span v-if="observedRange" class="text-caption text-medium-emphasis">{{ observedRange }}</span>
      <span v-else-if="scope?.parameters" class="text-caption text-medium-emphasis">
        {{ t('operationsAnalytics.parameters.operatingDayHint', { time: clockTime(scope.parameters.operatingDayStartMinute) }) }}
      </span>
    </div>
    <ul v-if="scope?.roomIds.length" class="operations-coverage-rooms" :aria-label="t('operationsAnalytics.rooms')" tabindex="0">
      <li v-for="roomId in scope.roomIds" :key="roomId"><OperationsRoomBadge :room="roomIdentity(roomId)"/></li>
    </ul>
    <dl class="operations-coverage-metrics">
      <div v-for="metric in metrics" :key="metric.key" class="operations-coverage-metric">
        <dt class="text-caption text-medium-emphasis">{{ t('operationsAnalytics.coverage.' + metric.key + 'Label') }}</dt>
        <dd :class="metric.color">{{ metric.value }}</dd>
      </div>
    </dl>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAnalyticsQuery, OperationsAnalyticsReportStatus } from '@/models/operationsAnalytics'
import { clockTime } from '@/models/operationsAnalyticsParameters'
import { formatNumber } from '@/utilities/format'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { reportingDate, reportingTime, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  status: OperationsAnalyticsReportStatus
  scope?: OperationsAnalyticsQuery
  roomIdentity: (id: string) => OperationsRoomIdentity
}>()
const { t, te, locale } = useI18n()
const stateLabel = computed(() =>
{
  const { status, errorCode } = props.status
  const errorKey = 'taskHistory.errors.' + errorCode
  return status === 'Failed' && errorCode && te(errorKey) ? t(errorKey) : t('operationsAnalytics.states.' + status)
})
const dateRange = computed(() => props.scope ? t('operationsAnalytics.range', {
  from: reportingDate(props.scope.startDate, locale.value), to: reportingDate(props.scope.endDate, locale.value),
}) : '')
const observedRange = computed(() =>
{
  const report = props.status.report
  if (!report?.fromUtc || !report.toUtc) { return '' }
  return t('operationsAnalytics.parameters.observedRange', {
    from: reportingTime(report.fromUtc, locale.value, report.timeZone),
    to: reportingTime(report.toUtc, locale.value, report.timeZone),
    zone: report.timeZone,
  })
})
const metrics = computed(() =>
{
  const coverage = props.status.coverage
  const pairs = [{ key: 'indexed', value: formatNumber(coverage.indexedSessions) + ' / ' + formatNumber(coverage.selectedSessions), color: '' }]
  if (coverage.sourceCount > 0)
  {
    pairs.push({ key: 'sources', value: formatNumber(coverage.sourceCount - coverage.missingSourceCount) + ' / ' + formatNumber(coverage.sourceCount), color: '' })
  }
  for (const [key, value, color] of [
    ['pending', coverage.pendingSessions, ''], ['missing', coverage.missingSessions, 'text-warning'],
    ['failed', coverage.failedSessions, 'text-error'], ['gaps', coverage.coverageGaps, 'text-warning'],
  ] as const)
  {
    if (value > 0)
    {
      pairs.push({ key, value: formatNumber(value), color })
    }
  }
  return pairs
})
</script>

<style scoped>
.operations-coverage-context, .operations-coverage-rooms {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 12px;
  min-width: 0;
  margin-bottom: 12px;
}

.operations-coverage-range {
  font-variant-numeric: tabular-nums;
}

.operations-coverage-rooms {
  flex-wrap: nowrap;
  gap: 6px;
  overflow-x: auto;
  scrollbar-width: thin;
  list-style: none;
  padding-inline-start: 0;
}

.operations-coverage-rooms > li {
  flex: 0 0 auto;
  min-width: 0;
  max-width: 100%;
}

.operations-coverage-rooms:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 2px;
}

.operations-coverage-metrics {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 8.5rem), 1fr));
  gap: 8px;
}

.operations-coverage-metric {
  min-width: 0;
  padding: 8px 12px;
  border: 1px solid rgba(var(--v-theme-on-surface), .08);
  border-radius: var(--v-border-radius-lg, 12px);
  background: rgba(var(--v-theme-on-surface), .025);
}

.operations-coverage-metric dd {
  margin-top: 2px;
  margin-inline-start: 0;
  font-size: 1.0625rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
}
</style>
