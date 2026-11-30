<template>
  <div class="user-analysis">
    <ContentCard :title="t('operationsAnalytics.rankings.percentiles')">
      <OperationsDataTable v-if="percentileRows.length" :label="t('operationsAnalytics.rankings.percentiles')"
                           :headers="percentileHeaders" :rows="percentileRows"/>
      <v-progress-linear v-else-if="loading" indeterminate color="primary"
                         :aria-label="t('operationsAnalytics.rankings.percentiles')"/>
      <p v-else class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.noValues') }}</p>
    </ContentCard>

    <ContentCard :title="t('operationsAnalytics.rankings.title')">
      <template v-if="result" #suffix>
        <span class="text-caption text-medium-emphasis">{{ t('operationsAnalytics.rankings.matches', { count: formatNumber(result.total) }) }}</span>
      </template>
      <form class="ranking-filters" @submit.prevent="apply">
        <v-select v-model="rankBy" :items="rankingOptions" :label="t('operationsAnalytics.rankings.order')"
                  density="compact" hide-details/>
        <v-text-field v-model="maxRank" type="number" min="1" step="1" :label="t('operationsAnalytics.rankings.maxRank')"
                      density="compact" hide-details/>
        <v-text-field v-model="minRevenue" type="number" min="0" step="any" :label="t('operationsAnalytics.rankings.minRevenue')"
                      density="compact" hide-details/>
        <v-text-field v-model="minRevenueShare" type="number" min="0" max="100" step="any" suffix="%"
                      :label="t('operationsAnalytics.rankings.minRevenueShare')" density="compact" hide-details/>
        <v-text-field v-model="minInteractions" type="number" min="0" step="1"
                      :label="t('operationsAnalytics.rankings.minInteractions')" density="compact" hide-details/>
        <v-autocomplete v-if="roomOptions.length > 1" v-model="roomId" :items="roomOptions" item-value="id"
                        :label="t('operationsAnalytics.room')" density="compact" hide-details clearable>
          <template #item="{ props: itemProps, item }">
            <v-list-item v-bind="itemProps" :title="undefined">
              <template #title><OperationsRoomBadge :room="item.room"/></template>
            </v-list-item>
          </template>
          <template #selection="{ item }"><OperationsRoomBadge :room="item.room"/></template>
        </v-autocomplete>
        <CardActions embedded>
          <v-btn type="submit" color="primary" size="small">{{ t('operationsAnalytics.rankings.apply') }}</v-btn>
        </CardActions>
      </form>
      <v-alert v-if="error" type="error" role="alert" class="mb-3">
        {{ error }}
        <v-btn variant="text" size="small" @click="load">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-progress-linear v-if="loading" indeterminate color="primary" class="mb-2"
                         :aria-label="t('operationsAnalytics.rankings.title')"/>
      <AnalyticsTable v-if="result?.items.length" :label="t('operationsAnalytics.rankings.title')" max-height="34rem" fixed-header>
        <thead>
          <tr>
            <th scope="col">{{ t('operationsAnalytics.rankings.rank') }}</th>
            <th scope="col">{{ t('views.common.user') }}</th>
            <th v-if="showRankMetric" scope="col" class="text-end">{{ t('operationsAnalytics.rankings.metrics.' + selectedMetric) }}</th>
            <th scope="col" class="text-end">{{ t('operationsAnalytics.observedRevenue') }}</th>
            <th scope="col" class="text-end" :title="t('operationsAnalytics.rankings.shareDenominator')">{{ t('operationsAnalytics.rankings.share') }}</th>
            <th scope="col" class="text-end">{{ t('operationsAnalytics.interactionCount') }}</th>
            <th scope="col">{{ t('operationsAnalytics.rankings.roomRelations') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in result.items" :key="item.uid">
            <td class="mono text-caption muted">{{ formatNumber(item.rank) }}</td>
            <th scope="row" class="analytics-table-user">
              <AnalyticsUserIdentity :user-id="item.uid" :user-name="item.userName || t('operationsAnalytics.unknownUserName')"
                                     as-button :aria-label="t('operationsAnalytics.rankings.openUser', {
                                       name: item.userName || t('operationsAnalytics.unknownUserName'), uid: item.uid,
                                     })"
                                     @click="$emit('user', item.uid)"/>
            </th>
            <td v-if="showRankMetric" class="text-end font-weight-medium">{{ metricValue(item, selectedMetric) }}</td>
            <td class="text-end" :class="{ 'font-weight-medium': selectedMetric === 'Revenue' }">{{ formatMoney(item.observedAmount) }}</td>
            <td class="text-end">{{ item.revenueShare == null ? '—' : percent(item.revenueShare) }}</td>
            <td class="text-end" :class="{ 'font-weight-medium': selectedMetric === 'Interactions' }">{{ formatNumber(item.interactionCount) }}</td>
            <td>
              <div class="ranking-room-list">
                <div v-for="room in item.rooms" :key="room.roomId" class="ranking-room">
                  <OperationsRoomBadge :room="roomIdentity(room.roomId)"/>
                  <span class="text-caption text-medium-emphasis">{{ t('operationsAnalytics.rankings.roomStats', {
                    count: formatNumber(room.interactionCount), amount: formatMoney(room.observedAmount),
                  }) }}</span>
                </div>
              </div>
            </td>
          </tr>
        </tbody>
      </AnalyticsTable>
      <p v-else-if="result && !loading" class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.rankings.empty') }}</p>
      <v-pagination v-if="pageCount > 1" v-model="page" :length="pageCount" :total-visible="5" size="small"
                    :disabled="loading"/>
    </ContentCard>
  </div>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import AnalyticsTable from '@/components/analytics/AnalyticsTable.vue'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import CardActions from '@/components/common/CardActions.vue'
import type { OperationsAnalyticsRankBy, OperationsAnalyticsRankingItem, OperationsAnalyticsRankingPage,
  OperationsAnalyticsRankingQuery, OperationsAnalyticsReport, OperationsAnalyticsValueInsights } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { percent, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const emit = defineEmits<{
  user: [uid: string]
  'value-insights': [insights: OperationsAnalyticsValueInsights | null | undefined]
  unavailable: []
}>()
const { t } = useI18n()
const ranks: OperationsAnalyticsRankBy[] = ['Revenue', 'Interactions', 'Rooms', 'SuperChat', 'Gifts', 'Guard']
const rankingOptions = computed(() => ranks.map(value => ({ title: t('operationsAnalytics.rankings.metrics.' + value), value })))
const roomOptions = computed(() => props.report.query.roomIds.map(id =>
{
  const room = props.roomIdentity(id)
  return { id, room, title: room.name }
}))
const rankBy = ref<OperationsAnalyticsRankBy>('Revenue')
const roomId = ref<string | null>(null)
const maxRank = ref('')
const minRevenue = ref('')
const minRevenueShare = ref('')
const minInteractions = ref('')
const filters = shallowRef<Omit<OperationsAnalyticsRankingQuery, 'page'>>({ rankBy: 'Revenue' })
const selectedMetric = ref<OperationsAnalyticsRankBy>('Revenue')
const showRankMetric = computed(() => selectedMetric.value !== 'Revenue' && selectedMetric.value !== 'Interactions')
const page = ref(1)
const result = shallowRef<OperationsAnalyticsRankingPage>()
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
const pageCount = computed(() => result.value ? Math.ceil(result.value.total / result.value.pageSize) : 0)
const percentileHeaders = computed(() => [t('operationsAnalytics.rankings.metric'), t('operationsAnalytics.rankings.sample'), 'P95', 'P75', 'P50', 'P30'])
const percentileRows = computed(() => (result.value?.percentiles ?? []).map(item => [
  t('operationsAnalytics.rankings.population.' + item.metric), formatNumber(item.sampleSize),
  ...[item.p95, item.p75, item.p50, item.p30].map(value => value == null ? '—' :
    item.metric === 'Revenue' ? formatMoney(value) : formatNumber(value)),
]))

function optionalNumber(value: string): number | undefined
{
  const number = Number(value)
  return value.trim() && Number.isFinite(number) ? number : undefined
}

function apply(): void
{
  const minimumShare = optionalNumber(minRevenueShare.value)
  page.value = 1
  filters.value = {
    rankBy: rankBy.value,
    maxRank: optionalNumber(maxRank.value),
    minRevenue: optionalNumber(minRevenue.value),
    minRevenueShare: minimumShare === undefined ? undefined : minimumShare / 100,
    minInteractions: optionalNumber(minInteractions.value),
    roomId: roomId.value ?? undefined,
  }
}

function metricValue(item: OperationsAnalyticsRankingItem, metric: OperationsAnalyticsRankBy): string
{
  switch (metric)
  {
    case 'Interactions': return formatNumber(item.interactionCount)
    case 'Rooms': return formatNumber(item.roomCount)
    case 'SuperChat': return formatMoney(item.superChatAmount)
    case 'Gifts': return formatMoney(item.giftAmount)
    case 'Guard': return formatMoney(item.guardAmount)
    case 'Revenue': return formatMoney(item.observedAmount)
  }
}

async function load(): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  const query = { ...filters.value, page: page.value }
  error.value = ''
  loading.value = true
  if (!result.value) { emit('value-insights', undefined) }
  try
  {
    const data = await OperationsAnalyticsAPI.rankings(props.report.reportId, query, signal)
    if (!signal.aborted)
    {
      if (!result.value || (data.valueInsights && !result.value.valueInsights))
      {
        emit('value-insights', data.valueInsights ?? null)
      }
      result.value = data
      selectedMetric.value = query.rankBy
    }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      if (value instanceof ApiError && [401, 403, 404].includes(value.status))
      {
        result.value = undefined
        emit('unavailable')
      }
      if (!result.value) { emit('value-insights', null) }
      error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
    }
  }
  finally
  {
    if (!signal.aborted) { loading.value = false }
  }
}

watch([() => props.report.reportId, filters, page], ([reportId], previous) =>
{
  if (reportId !== previous[0]) { result.value = undefined }
  void load()
}, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>

<style scoped>
.user-analysis {
  display: grid;
  gap: var(--ui-layout-gap);
}

.ranking-filters {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-block-end: 12px;
}

.ranking-filters > :not(.card-actions) {
  flex: 1 1 7.5rem;
  min-width: 0;
}

.ranking-room-list {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 8px;
  min-width: 14rem;
  padding-block: 6px;
}

.ranking-room {
  display: grid;
  justify-items: start;
  gap: 2px;
}
</style>
