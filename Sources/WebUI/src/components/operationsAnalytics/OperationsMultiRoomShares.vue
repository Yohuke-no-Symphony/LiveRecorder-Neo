<template>
  <OperationsChartCard class="multi-room-shares" :title="title" :description="description" :headers="headers" :rows="rows"
                       :option="option" :height="Math.max(164, 68 + visibleRooms * 35)">
    <template #controls>
      <div class="multi-room-controls">
        <form class="multi-room-filters" @submit.prevent="apply">
          <v-autocomplete v-model="draft.requiredRoomIds" :items="roomOptions" item-title="name" item-value="id"
                          :label="label('requiredRooms')" density="compact" multiple chips clearable hide-details>
            <template #item="{ item, props: optionProps }">
              <v-list-item v-bind="optionProps" :title="undefined" role="option">
                <template #prepend="{ isSelected }">
                  <v-checkbox-btn :model-value="isSelected" :ripple="false" tabindex="-1" aria-hidden="true" @click.prevent/>
                </template>
                <template #title><OperationsRoomBadge :room="item"/></template>
              </v-list-item>
            </template>
            <template #chip="{ item, props: chipProps }">
              <v-chip v-bind="chipProps"><OperationsRoomBadge :room="item"/></v-chip>
            </template>
          </v-autocomplete>
          <div class="multi-room-fields">
            <v-text-field v-for="field in numericFields" :key="field.key" :model-value="draft[field.key] ?? ''"
                          :label="label(field.key)" type="number" :min="field.min" :max="field.max" :step="field.step"
                          :required="field.key === 'minRooms'" density="compact" hide-details="auto"
                          @update:model-value="draft[field.key] = numberFromField($event)"/>
          </div>
          <CardActions embedded>
            <v-btn type="submit" color="primary" size="small" :loading="loading" :disabled="!valid">
              {{ t('operationsAnalytics.rankings.apply') }}
            </v-btn>
          </CardActions>
        </form>
        <v-alert v-if="error" type="error" density="compact" role="alert">
          {{ error }}
          <v-btn type="button" variant="text" size="small" @click="load">{{ t('core.errors.retry') }}</v-btn>
        </v-alert>
        <div v-if="result" class="multi-room-results">
          <span role="status" class="text-body-2">{{ label('matches', {
            count: formatNumber(result.matchingUsers), amount: formatMoney(result.observedAmount),
          }) }}</span>
          <div v-if="result.matchingUsers" role="group" :aria-label="label('mode')" class="multi-room-mode">
            <v-btn v-for="choice in modes" :key="choice" type="button" size="small" color="primary"
                   :variant="mode === choice ? 'tonal' : 'text'" :aria-pressed="mode === choice" @click="mode = choice">
              {{ label(choice) }}
            </v-btn>
          </div>
        </div>
      </div>
    </template>
    <template #empty>
      <v-progress-linear v-if="loading" color="primary" indeterminate :aria-label="title"/>
      <p v-else-if="result" class="text-body-2 text-medium-emphasis">{{ label('noMatches') }}</p>
    </template>
  </OperationsChartCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import CardActions from '@/components/common/CardActions.vue'
import type { OperationsAnalyticsMultiRoomShares, OperationsAnalyticsMultiRoomSharesQuery,
  OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { numberFromField } from '@/models/operationsAnalyticsParameters'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { chartRoomBadges, chartRoomTooltipTitle, percent, useReportChartStyle, type OperationsRoomIdentity } from './reportDisplay'

interface NumberField
{
  key: 'minRooms' | 'maxRooms' | 'minRevenue' | 'minInteractions'
  min: number
  max?: number
  step: number | 'any'
}

const MAX_ROOM_COUNT = 2_147_483_647
const MAX_VISIBLE_ROOMS = 7
const numericFields: NumberField[] = [
  { key: 'minRooms', min: 2, max: MAX_ROOM_COUNT, step: 1 },
  { key: 'maxRooms', min: 2, max: MAX_ROOM_COUNT, step: 1 },
  { key: 'minRevenue', min: 0, step: 'any' },
  { key: 'minInteractions', min: 0, max: Number.MAX_SAFE_INTEGER, step: 1 },
]
const modes = ['byUsers', 'byRevenue'] as const
const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const emit = defineEmits<{ stale: [] }>()
const { t } = useI18n()
const { axes, colors, palette } = useReportChartStyle()
const label = (key: string, values = {}) => t('operationsAnalytics.multiRoomShares.' + key, values)
const title = computed(() => label('title'))
const mode = ref<typeof modes[number]>('byUsers')
const byRevenue = computed(() => mode.value === 'byRevenue')
const roomOptions = computed(() => props.report.query.roomIds.map(id => ({ id, ...props.roomIdentity(id) })))
const draft = ref(defaultQuery())
const applied = shallowRef(defaultQuery())
const result = shallowRef<OperationsAnalyticsMultiRoomShares>()
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined

const valid = computed(() =>
{
  const { minRooms, maxRooms, minRevenue, minInteractions } = draft.value
  return minRooms !== undefined && Number.isInteger(minRooms) && minRooms >= 2 && minRooms <= MAX_ROOM_COUNT &&
    (maxRooms === undefined || Number.isInteger(maxRooms) && maxRooms >= minRooms && maxRooms <= MAX_ROOM_COUNT) &&
    (minRevenue === undefined || Number.isFinite(minRevenue) && minRevenue >= 0) &&
    (minInteractions === undefined || Number.isSafeInteger(minInteractions) && minInteractions >= 0)
})
const valueLabel = computed(() => byRevenue.value ? t('operationsAnalytics.observedRevenue') : t('operationsAnalytics.users'))
const shareLabel = computed(() => label(byRevenue.value ? 'revenueShare' : 'userShare'))
const description = computed(() =>
{
  if (!result.value?.matchingUsers) { return undefined }
  if (!byRevenue.value) { return label('userShareDescription') }
  return label(result.value.observedAmount > 0 ? 'revenueShareDescription' : 'noRevenue')
})
const headers = computed(() => [t('operationsAnalytics.room'), valueLabel.value, shareLabel.value])
const points = computed(() => result.value?.matchingUsers ? result.value.rooms.map(room => ({
  id: room.roomId,
  room: props.roomIdentity(room.roomId),
  value: byRevenue.value ? room.observedAmount : room.users,
  ratio: byRevenue.value ? room.revenueShare : room.userShare,
})).sort((left, right) => right.value - left.value) : [])
const visibleRooms = computed(() => Math.min(MAX_VISIBLE_ROOMS, points.value.length))
const rows = computed(() => points.value.map(point => [[point.room], formatValue(point.value), formattedShare(point.ratio)]))
const option = computed<EChartsCoreOption | undefined>(() =>
{
  const groups = points.value
  if (!groups.some(group => group.ratio !== null)) { return undefined }
  const zoom = groups.length > visibleRooms.value
  const badges = chartRoomBadges(groups.map(group => [group.id, group.room]), colors.value['on-surface']!, colors.value['surface-variant']!)
  return {
    animation: false, color: [palette.value[byRevenue.value ? 1 : 0]],
    grid: { left: 12, right: zoom ? 24 : 12, top: 12, bottom: 12, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' },
    tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
    {
      const group = groups[events[0]?.dataIndex ?? -1]
      if (!group) { return }
      return { title: [chartRoomTooltipTitle(group.room)], rows: [
        { label: valueLabel.value, value: formatValue(group.value) },
        { label: shareLabel.value, value: formattedShare(group.ratio) },
      ] }
    }, { trigger: 'axis' }),
    xAxis: { ...axes.value, type: 'value', min: 0, max: 1, interval: .25,
      axisLabel: { ...axes.value.axisLabel, formatter: percent, hideOverlap: true } },
    yAxis: { ...axes.value, type: 'category', inverse: true, data: groups.map(group => group.id), axisTick: { show: false },
      axisLabel: { ...axes.value.axisLabel, interval: 0, rich: badges.rich, formatter: (id: string) => badges.format(id, 7) ?? '' } },
    dataZoom: zoom ? [{ type: 'slider', yAxisIndex: 0, orient: 'vertical', right: 4, top: 12, bottom: 12, width: 12,
      startValue: 0, endValue: visibleRooms.value - 1, zoomLock: true, showDataShadow: false, showDetail: false, brushSelect: false }] : undefined,
    series: [{ name: shareLabel.value, type: 'bar', barMaxWidth: 20, data: groups.map(group => group.ratio ?? null) }],
  }
})

watch(() => props.report.reportId, () =>
{
  draft.value = defaultQuery()
  applied.value = defaultQuery()
  mode.value = 'byUsers'
  void load()
}, { immediate: true })
onScopeDispose(() => controller?.abort())

function defaultQuery(): OperationsAnalyticsMultiRoomSharesQuery
{
  return { requiredRoomIds: [], minRooms: 2 }
}

function apply(): void
{
  if (!valid.value) { return }
  applied.value = { ...draft.value, requiredRoomIds: [...draft.value.requiredRoomIds] }
  void load()
}

function formatValue(value: number): string
{
  return byRevenue.value ? formatMoney(value) : formatNumber(value)
}

function formattedShare(value: number | null): string
{
  return value === null ? '—' : percent(value)
}

async function load(): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  loading.value = true
  result.value = undefined
  error.value = ''
  try
  {
    const shares = await OperationsAnalyticsAPI.multiRoomShares(props.report.reportId, applied.value, signal)
    if (!signal.aborted) { result.value = shares }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      if (value instanceof ApiError && [401, 403, 404, 409].includes(value.status)) { emit('stale') }
      error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
    }
  }
  finally
  {
    if (!signal.aborted) { loading.value = false }
  }
}
</script>

<style scoped>
.multi-room-shares :deep(.operations-chart-controls > .multi-room-controls) {
  flex-basis: 100%;
  max-width: none;
}

.multi-room-controls, .multi-room-filters {
  display: grid;
  gap: 8px;
}

.multi-room-fields, .multi-room-results, .multi-room-mode {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.multi-room-fields > * {
  flex: 1 1 9rem;
  min-width: 0;
}

.multi-room-results {
  justify-content: space-between;
}

@media (max-width: 600px) {
  .multi-room-fields > * {
    flex-basis: 100%;
  }
}
</style>
