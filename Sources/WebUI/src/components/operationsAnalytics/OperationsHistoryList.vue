<template>
  <ContentCard :title="t('operationsAnalytics.history.title')">
    <template #header-actions>
      <v-btn icon="mdi-refresh" variant="text" size="small" :loading="loading"
             :aria-label="t('replay.refresh')" @click="load(state.page)"/>
    </template>
    <OperationsHistoryFilters :report-type="reportType" :state="state" @apply="apply"/>
    <ContentLoadError v-if="error" :message="error" class="mb-3" @retry="load(requestedPage)"/>
    <ContentLoading v-if="!history && !error">
      <div class="history-list" aria-hidden="true">
        <div v-for="index in 3" :key="index" class="history-entry">
          <div class="history-entry-open">
            <span class="history-entry-details">
              <span v-if="reportType === 'user'" class="history-entry-identity">
                <SkeletonBlock width="28px" height="28px" rounded="50%"/><SkeletonBlock width="10ch"/>
              </span>
              <span class="history-entry-range"><SkeletonBlock width="18ch"/></span>
              <span class="history-entry-rooms"><OperationsRoomBadge/><OperationsRoomBadge/></span>
            </span>
            <span class="history-entry-meta">
              <SkeletonBlock width="4em" height="18px" rounded="8px"/>
              <span class="text-caption"><SkeletonBlock width="17ch"/></span>
            </span>
          </div>
          <SkeletonBlock width="32px" height="32px" rounded="50%"/>
        </div>
      </div>
    </ContentLoading>
    <div v-else-if="history?.items.length" class="history-list" role="list">
      <div v-for="item in history.items" :key="item.id" class="history-entry" role="listitem">
        <button type="button" class="history-entry-open" @click="$emit('open', item.id)">
          <span class="history-entry-details">
            <span v-if="item.query.uid" class="history-entry-identity">
              <AnalyticsUserIdentity :user-id="item.query.uid" :user-name="item.userName?.trim() || t('operationsAnalytics.unknownUserName')"
                                     :show-uid="!item.userName?.trim()" display-only/>
            </span>
            <span class="history-entry-range" :class="{ 'text-caption text-medium-emphasis': item.query.uid }">{{ dateRange(item) }}</span>
            <span class="history-entry-rooms">
              <OperationsRoomBadge v-for="id in item.query.roomIds.slice(0, visibleRoomCount)" :key="id"
                                   :room="roomIdentity(id, item.rooms.find(room => room.id === id))"/>
              <span v-if="item.query.roomIds.length > visibleRoomCount" class="text-caption text-medium-emphasis"
                    :title="roomNames(item)">{{ t('operationsAnalytics.moreRooms', { count: item.query.roomIds.length - visibleRoomCount }) }}</span>
            </span>
          </span>
          <span class="history-entry-meta">
            <v-chip size="x-small" :color="stateColor(item.status)">{{ t('operationsAnalytics.history.states.' + item.status) }}</v-chip>
            <time :datetime="item.createdAtUtc" class="text-caption text-medium-emphasis">{{
              reportingTime(item.createdAtUtc, locale, item.timeZone) }}</time>
          </span>
        </button>
        <v-btn v-if="item.canDelete" icon="mdi-trash-can-outline" variant="text" size="small"
               :aria-label="t('operationsAnalytics.history.deleteItem', { range: dateRange(item) })"
               @click="deleteTarget = item"/>
      </div>
    </div>
    <EmptyState v-else-if="history" icon="mdi-history" :title="t(hasFilters ? 'operationsAnalytics.history.filters.empty' : 'operationsAnalytics.history.empty')"/>
    <v-pagination v-if="pageCount > 1" :model-value="state.page" :length="pageCount" :total-visible="5" size="small"
                  :disabled="loading" @update:model-value="load"/>
    <ConfirmDialog v-model="deleteOpen" :title="t('operationsAnalytics.history.deleteTitle')"
                   :message="t('operationsAnalytics.history.deleteDescription')" :error="deleteError" :busy="deleting"
                   :action-label="t('operationsAnalytics.history.delete')" danger @confirm="deleteReport"/>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onMounted, onScopeDispose, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import type { OperationsAnalyticsHistoryFilterOption, OperationsAnalyticsHistoryFilters, OperationsAnalyticsHistoryItem,
  OperationsAnalyticsHistoryPage, OperationsAnalyticsReportState, OperationsAnalyticsReportType, OperationsAnalyticsRoom } from '@/models/operationsAnalytics'
import OperationsHistoryFilters from './OperationsHistoryFilters.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { initialHistoryState, type OperationsHistoryState } from './operationsHistoryState'
import { reportingDate, reportingTime, type OperationsRoomIdentity } from './reportDisplay'

const props = withDefaults(defineProps<{
  reportType?: OperationsAnalyticsReportType
  roomIdentity: (id: string, saved?: OperationsAnalyticsRoom) => OperationsRoomIdentity
  initialState?: OperationsHistoryState
}>(), { reportType: 'room' })
const emit = defineEmits<{ open: [id: string]; 'update:state': [state: OperationsHistoryState, type: OperationsAnalyticsReportType] }>()
const { t, locale } = useI18n()
const visibleRoomCount = 4
const history = shallowRef<OperationsAnalyticsHistoryPage>()
const state = shallowRef(props.initialState ?? initialHistoryState())
const hasFilters = computed(() => Object.keys(state.value.filters).length > 0)
const pageCount = computed(() => history.value ? Math.ceil(history.value.total / history.value.pageSize) : 0)
const error = ref('')
const loading = ref(false)
const deleteTarget = shallowRef<OperationsAnalyticsHistoryItem>()
const deleteError = ref('')
const deleting = ref(false)
const deleteOpen = computed({
  get: () => Boolean(deleteTarget.value),
  set: open =>
  {
    if (!open)
    {
      deleteTarget.value = undefined
      deleteError.value = ''
    }
  },
})
let listRequest: AbortController | undefined
let deleteRequest: AbortController | undefined
let requestedPage = state.value.page

function setState(value: OperationsHistoryState): void
{
  state.value = value
  emit('update:state', value, props.reportType)
}

function apply(filters: OperationsAnalyticsHistoryFilters, identities: OperationsAnalyticsHistoryFilterOption[]): void
{
  setState({ filters, identities, page: 1 })
  history.value = undefined
  void load(1)
}

function dateRange(item: OperationsAnalyticsHistoryItem): string
{
  const from = reportingDate(item.query.startDate, locale.value)
  return item.query.startDate === item.query.endDate ? from : t('operationsAnalytics.range', {
    from, to: reportingDate(item.query.endDate, locale.value),
  })
}

function roomNames(item: OperationsAnalyticsHistoryItem): string
{
  return item.query.roomIds.map(id => props.roomIdentity(id, item.rooms.find(room => room.id === id)).name).join(' · ')
}

function stateColor(status: OperationsAnalyticsReportState): string | undefined
{
  switch (status)
  {
    case 'Completed': return 'success'
    case 'Partial':
    case 'Stale': return 'warning'
    case 'Failed': return 'error'
    case 'Empty': return undefined
    default: return 'primary'
  }
}

async function load(requestPage: number): Promise<void>
{
  requestedPage = requestPage
  listRequest?.abort()
  listRequest = new AbortController()
  const { signal } = listRequest
  loading.value = true
  error.value = ''
  try
  {
    const result = await OperationsAnalyticsAPI.history(requestPage, props.reportType, signal, state.value.filters)
    if (!signal.aborted)
    {
      const lastPage = Math.max(1, Math.ceil(result.total / result.pageSize))
      if (result.page > lastPage)
      {
        await load(lastPage)
        return
      }
      history.value = result
      if (state.value.page !== result.page) { setState({ ...state.value, page: result.page }) }
    }
  }
  catch (value)
  {
    if (!signal.aborted) { error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed') }
  }
  finally
  {
    if (!signal.aborted) { loading.value = false }
  }
}

async function deleteReport(): Promise<void>
{
  const target = deleteTarget.value
  if (!target || deleting.value) { return }
  deleteRequest = new AbortController()
  const { signal } = deleteRequest
  deleting.value = true
  deleteError.value = ''
  try
  {
    await OperationsAnalyticsAPI.remove(target.id, signal)
    if (signal.aborted) { return }
    deleteOpen.value = false
    await load(state.value.page)
  }
  catch (value)
  {
    if (!signal.aborted) { deleteError.value = value instanceof Error ? value.message : t('operationsAnalytics.history.deleteFailed') }
  }
  finally
  {
    if (!signal.aborted) { deleting.value = false }
  }
}

onMounted(() => void load(state.value.page))
onScopeDispose(() =>
{
  listRequest?.abort()
  deleteRequest?.abort()
})
</script>

<style scoped>
.history-list {
  display: grid;
  gap: 8px;
}

.history-entry {
  display: flex;
  align-items: center;
  gap: 4px;
  padding-inline-end: 8px;
  border: 1px solid rgba(var(--v-theme-on-surface), .12);
  border-radius: 12px;
}

.history-list[role="list"] .history-entry:hover {
  border-color: rgba(var(--v-theme-primary), .35);
  background: rgba(var(--v-theme-primary), .035);
}

.history-entry-open {
  flex: 1;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  min-width: 0;
  padding: 10px 12px;
  appearance: none;
  border: 0;
  background: transparent;
  color: inherit;
  font: inherit;
  cursor: pointer;
  text-align: start;
  border-radius: inherit;
}

.history-entry-open:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: -2px;
}

.history-list[aria-hidden] .history-entry-open {
  cursor: default;
}

.history-entry-details, .history-entry-meta {
  display: grid;
  justify-items: start;
  gap: 4px;
  min-width: 0;
}

.history-entry-range {
  font-size: .9rem;
  font-weight: 600;
}

.history-entry-identity {
  display: inline-flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
  font-weight: 600;
}

.history-entry-rooms {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px;
  min-width: 0;
}

.history-entry-meta {
  flex: none;
  justify-items: end;
}

@media (max-width: 600px) {
  .history-entry-open {
    align-items: flex-start;
    flex-direction: column;
    gap: 6px;
  }

  .history-entry-meta {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 8px;
  }
}
</style>
