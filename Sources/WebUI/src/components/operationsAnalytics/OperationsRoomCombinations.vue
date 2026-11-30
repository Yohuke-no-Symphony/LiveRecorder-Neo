<template>
  <ContentCard :title="t('operationsAnalytics.combinations')">
    <template #suffix>{{ formatNumber(report.combinationCount) }}</template>
    <v-alert v-if="error" type="error" role="alert" class="mb-3">
      {{ error }}
      <v-btn variant="text" size="small" :disabled="loading" @click="load(requestedPage)">{{ t('core.errors.retry') }}</v-btn>
    </v-alert>
    <v-progress-linear v-if="loading" indeterminate color="primary" :aria-label="t('operationsAnalytics.combinations')"/>
    <OperationsDataTable v-if="rows.length" :label="t('operationsAnalytics.combinations')" :headers="headers" :rows="rows"/>
    <p v-else-if="!loading && !error" class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.noValues') }}</p>
    <template v-if="page && page.total > 0" #actions>
      <span class="text-caption text-medium-emphasis me-auto" aria-live="polite">{{ pageRange }}</span>
      <v-btn icon="mdi-chevron-left" size="small" variant="text" :aria-label="t('operationsAnalytics.previousPage')"
             :disabled="loading || page.page <= 1" @click="load(page.page - 1)"/>
      <v-btn icon="mdi-chevron-right" size="small" variant="text" :aria-label="t('operationsAnalytics.nextPage')"
             :disabled="loading || page.page * page.pageSize >= page.total" @click="load(page.page + 1)"/>
    </template>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import type { OperationsAnalyticsCombinations, OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import { formatShare, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const emit = defineEmits<{ stale: [] }>()
const { t } = useI18n()
const page = shallowRef<OperationsAnalyticsCombinations>()
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
const headers = computed(() => ['rooms', 'users', 'totalShare', 'observedRevenue'].map(key => t('operationsAnalytics.' + key)))
const rows = computed(() => (page.value?.items ?? []).map(item => [
  item.roomIds.map(id => props.roomIdentity(id)), formatNumber(item.users),
  formatShare(item.users, props.report.totals.interactionUsers), formatMoney(item.observedAmount),
]))
const pageRange = computed(() =>
{
  const current = page.value
  return current ? t('operationsAnalytics.pageRange', {
    first: formatNumber((current.page - 1) * current.pageSize + 1),
    last: formatNumber(Math.min(current.page * current.pageSize, current.total)), total: formatNumber(current.total),
  }) : ''
})

async function load(number: number): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  requestedPage.value = number
  error.value = ''
  if (props.report.combinationCount === 0)
  {
    loading.value = false
    return
  }
  loading.value = true
  try
  {
    const result = await OperationsAnalyticsAPI.combinations(props.report.reportId, number, signal)
    if (!signal.aborted)
    {
      page.value = result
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

watch(() => props.report.reportId, () =>
{
  page.value = undefined
  void load(1)
}, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>
