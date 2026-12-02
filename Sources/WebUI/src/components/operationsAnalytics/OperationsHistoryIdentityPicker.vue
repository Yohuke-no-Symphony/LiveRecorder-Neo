<template>
  <v-autocomplete v-model="selectedIds" v-model:menu="menu" v-model:search="search" :items="choices"
                  item-title="title" item-value="id" :label="label" :placeholder="t(reportType === 'user'
                    ? 'operationsAnalytics.history.filters.searchUsers' : 'operationsAnalytics.history.filters.searchStreamers')"
                  density="compact" multiple chips closable-chips
                  clearable no-filter hide-selected hide-details :loading="loading">
    <template #item="{ item, props: option }">
      <v-list-item v-bind="option" role="option" :title="undefined">
        <template #title>
          <AnalyticsUserIdentity v-if="reportType === 'user'" :user-id="item.id" :user-name="item.title" display-only show-uid/>
          <OperationsRoomBadge v-else :room="{ name: item.title, avatarUrl: item.avatarUrl }"/>
        </template>
        <template v-if="reportType === 'room'" #subtitle>{{ t('views.targets.roomId') }} {{ item.id }}</template>
      </v-list-item>
    </template>
    <template #chip="{ item, props: chip }">
      <v-chip v-bind="chip" size="small" closable :title="item.title + ' · ' + item.id">{{ item.title }}</v-chip>
    </template>
    <template #no-data>
      <v-list-item v-if="!loading && !error" :title="t('operationsAnalytics.history.filters.emptyOptions')"/>
    </template>
    <template #menu-footer>
      <v-alert v-if="error" type="error" density="compact" role="alert">
        {{ error }}
        <v-btn type="button" variant="text" size="small" @click="load(requestedPage)">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-btn v-else-if="hasMore" type="button" variant="text" size="small" block :loading="loading" :disabled="loading"
             @click="loadMore">{{ t('components.common.loadMore') }}</v-btn>
    </template>
  </v-autocomplete>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import type { OperationsAnalyticsHistoryFilterOption, OperationsAnalyticsReportType } from '@/models/operationsAnalytics'
import OperationsRoomBadge from './OperationsRoomBadge.vue'

const props = defineProps<{ reportType: OperationsAnalyticsReportType }>()
const selected = defineModel<OperationsAnalyticsHistoryFilterOption[]>({ required: true })
const { t } = useI18n()
const label = computed(() => t(props.reportType === 'user' ? 'operationsAnalytics.history.filters.users' : 'operationsAnalytics.history.filters.streamers'))
const menu = ref(false)
const search = ref('')
const term = computed(() => (search.value ?? '').trim())
const results = shallowRef<OperationsAnalyticsHistoryFilterOption[]>([])
const loading = ref(false)
const error = ref('')
const hasMore = ref(false)
const requestedPage = ref(1)
let request: AbortController | undefined
let debounce: ReturnType<typeof setTimeout> | undefined

const knownOptions = computed(() => new Map([...results.value, ...selected.value].map(item => [item.id, item])))
const choices = computed(() => [...knownOptions.value.values()].map(item => ({
  ...item, title: item.name?.trim() || t(props.reportType === 'user' ? 'operationsAnalytics.unknownUserName' : 'operationsAnalytics.unnamedRoom'),
})))
const selectedIds = computed({
  get: () => selected.value.map(item => item.id),
  set: (ids: string[]) => {
    selected.value = ids.flatMap(id => {
      const option = knownOptions.value.get(id)
      return option ? [option] : []
    })
  },
})

watch([menu, term], ([open, query]) =>
{
  clearTimeout(debounce)
  request?.abort()
  results.value = []
  error.value = ''
  hasMore.value = false
  requestedPage.value = 1
  loading.value = open
  if (open)
  {
    if (query) { debounce = setTimeout(() => void load(1), 200) }
    else { void load(1) }
  }
})
onScopeDispose(() =>
{
  clearTimeout(debounce)
  request?.abort()
})

function loadMore(): void
{
  if (!loading.value && hasMore.value) { void load(requestedPage.value + 1) }
}

async function load(page: number): Promise<void>
{
  request?.abort()
  request = new AbortController()
  const { signal } = request
  requestedPage.value = page
  loading.value = true
  error.value = ''
  try
  {
    const result = await OperationsAnalyticsAPI.historyFilterOptions(props.reportType, term.value, page, signal)
    if (!signal.aborted)
    {
      results.value = page === 1 ? result.items : [...results.value, ...result.items]
      requestedPage.value = result.page
      hasMore.value = result.hasMore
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
</script>
