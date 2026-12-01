<template>
  <ContentCard tag="section" class="operations-lookup-panel" :title="t('operationsAnalytics.sections.userLookup')"
               :title-id="titleId" :aria-labelledby="titleId" @keydown.esc.stop.prevent="emit('close')">
    <template #header-actions>
      <v-btn icon="mdi-close" variant="text" size="small" :aria-label="t('views.common.close')" @click="emit('close')"/>
    </template>
    <form ref="lookupForm" class="operations-lookup" @submit.prevent="lookup(uid)">
      <v-text-field v-model="uid" :label="t('operationsAnalytics.uid')" type="text" inputmode="numeric" required
                    pattern="[0-9]+" maxlength="19" autocomplete="off" density="compact" hide-details="auto"
                    :error-messages="validation"/>
      <CardActions embedded>
        <v-btn type="submit" color="primary" prepend-icon="mdi-magnify" :loading="loading" :disabled="!uid.trim()">
          {{ t('operationsAnalytics.lookup') }}
        </v-btn>
      </CardActions>
    </form>
    <v-alert v-if="error" type="error" class="mt-3" role="alert">{{ error }}</v-alert>
    <p v-if="searched && !detail && !error" class="text-body-2 text-medium-emphasis mt-3" role="status">{{ t('operationsAnalytics.noUser') }}</p>
    <div v-if="detail" class="operations-lookup-result">
      <div class="operations-lookup-identity">
        <h3 class="section-heading ma-0">{{ t('operationsAnalytics.userDetails') }}</h3>
        <AnalyticsUserIdentity :user-id="detail.uid" :user-name="detail.userName || t('operationsAnalytics.unknownUserName')" show-uid/>
      </div>
      <OperationsSummaryCards :cards="summary" compact/>
      <OperationsSummaryCards v-if="detail.activity" :cards="activitySummary" compact/>
      <OperationsDataTable :label="t('operationsAnalytics.roomOverview')" :headers="roomHeaders" :rows="roomRows"/>
      <div class="settings-grid">
        <OperationsChartCard :title="t('operationsAnalytics.hourlyActivity')" :rows="hourRows" :option="hourChart" :headers="hourHeaders"/>
        <OperationsMetricsBreakdown :metrics="detail.metrics"/>
      </div>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import type { OperationsAnalyticsReport, OperationsAnalyticsUserDetail } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import CardActions from '@/components/common/CardActions.vue'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsMetricsBreakdown from './OperationsMetricsBreakdown.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { formatShare, hourLabel, useReportChartStyle, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const emit = defineEmits<{ stale: []; close: [] }>()
const { t } = useI18n()
const { axes, palette } = useReportChartStyle()
const titleId = useId()
const lookupForm = ref<HTMLFormElement>()
const uid = defineModel<string>('uid', { required: true })
const detail = defineModel<OperationsAnalyticsUserDetail | undefined>('detail', { required: true })
const loading = ref(false)
const searched = ref(false)
const validation = ref('')
const error = ref('')
let controller: AbortController | undefined
const summary = computed(() => detail.value ? [
  { label: t('operationsAnalytics.roomCount'), value: formatNumber(detail.value.rooms.length) },
  { label: t('operationsAnalytics.insights.payingRooms'), value: formatNumber(detail.value.rooms.filter(room => room.metrics.payingUsers > 0).length) },
  { label: t('operationsAnalytics.insights.highestRoomRevenue'),
    value: formatMoney(detail.value.rooms.reduce((highest, room) => Math.max(highest, room.metrics.observedAmount), 0)) },
  { label: t('operationsAnalytics.observedRevenue'), value: formatMoney(detail.value.metrics.observedAmount) },
] : [])
const activitySummary = computed(() =>
{
  const activity = detail.value?.activity
  if (!activity) { return [] }
  const label = (key: string, values = {}) => t('operationsAnalytics.activity.' + key, values)
  const revisitStatus = activity.revisitEligible ? activity.returned ? 'returned' : 'notReturned' : 'revisitUnavailable'
  const minutes = formatNumber(props.report.query.parameters?.crossRoomWindowMinutes ?? 5)
  return [
    { label: label('activeDays'), value: formatNumber(activity.activeDays) },
    { label: label('activeSessions'), value: formatNumber(activity.activeSessions) },
    { label: label('revisitRate', { days: formatNumber(props.report.query.parameters?.revisitDays ?? 7) }), value: label(revisitStatus) },
    { label: label('shortOverlap', { minutes }), value: label(activity.hasShortRoomOverlap ? 'recorded' : 'unrecorded') },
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
const roomRows = computed(() => (detail.value?.rooms ?? []).map(room => [
  [props.roomIdentity(room.roomId)], formatMoney(room.metrics.observedAmount),
  formatShare(room.metrics.observedAmount, detail.value?.metrics.observedAmount ?? 0),
  formatMoney(room.metrics.superChatAmount), formatMoney(room.metrics.giftAmount), formatMoney(room.metrics.guardAmount),
  formatNumber(room.metrics.danmuCount), formatNumber(room.metrics.superChatCount), formatNumber(room.metrics.giftCount),
  formatNumber(room.metrics.guardCount), formatNumber(room.metrics.redPocketCount),
]))
const hourHeaders = computed(() => ['hour', 'interactionCount'].map(key => t('operationsAnalytics.' + key)))
const hours = computed(() => detail.value && Object.values(detail.value.interactionsByHour).some(value => value > 0)
  ? Array.from({ length: 24 }, (_, hour) => detail.value?.interactionsByHour[hour] ?? 0) : [])
const hourRows = computed(() => hours.value.map((count, hour) => [hourLabel(hour), formatNumber(count)]))
const hourChart = computed<EChartsCoreOption>(() => ({
  animation: false, color: [palette.value[0]],
  grid: { left: 8, right: 8, top: 12, bottom: 8, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' },
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const hour = events[0]?.dataIndex ?? -1
    const count = hours.value[hour]
    if (count === undefined) { return }
    return { title: hourLabel(hour), rows: [{ label: t('operationsAnalytics.interactionCount'), value: formatNumber(count), color: palette.value[0] }] }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'category', data: hours.value.map((_, hour) => hourLabel(hour)) },
  yAxis: { ...axes.value, type: 'value', minInterval: 1 },
  series: [{ type: 'bar', name: hourHeaders.value[1], barMaxWidth: 32, data: hours.value }],
}))

watch(uid, () => { validation.value = '' })
onScopeDispose(() => controller?.abort())

function focusInput(): void
{
  lookupForm.value?.querySelector('input')?.focus({ preventScroll: true })
}

function lookupUid(value: string): void
{
  uid.value = value
  void lookup(value)
}

defineExpose({ focusInput, lookupUid })

async function lookup(value: string): Promise<void>
{
  const entered = value.trim()
  if (!/^\d{1,19}$/.test(entered) || BigInt(entered) === 0n || BigInt(entered) > 9223372036854775807n)
  {
    validation.value = t('operationsAnalytics.invalidUid')
    return
  }
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  detail.value = undefined
  loading.value = true
  searched.value = false
  error.value = ''
  try
  {
    const found = await OperationsAnalyticsAPI.lookup(props.report.reportId, BigInt(entered).toString(), signal)
    if (!signal.aborted)
    {
      detail.value = found ?? undefined
      searched.value = true
    }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      if (value instanceof ApiError && [401, 403, 404, 409].includes(value.status))
      {
        emit('stale')
      }
      error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
    }
  }
  finally
  {
    if (!signal.aborted)
    {
      loading.value = false
    }
  }
}
</script>

<style scoped>
.operations-lookup-panel {
  display: flex;
  flex-direction: column;
  max-height: min(34rem, 56dvh);
}

.operations-lookup-panel :deep(.content-card-body) {
  overscroll-behavior: contain;
}

.operations-lookup {
  display: flex;
  align-items: start;
  flex-wrap: wrap;
  gap: 12px;
  max-width: 34rem;
}

.operations-lookup > .v-input {
  flex: 1 1 10rem;
  min-width: 0;
}

.operations-lookup :deep(.card-actions) {
  min-height: 40px;
}

.operations-lookup-result {
  display: grid;
  gap: 12px;
  min-width: 0;
  margin-block-start: 16px;
}

.operations-lookup-identity {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 12px;
}
</style>
