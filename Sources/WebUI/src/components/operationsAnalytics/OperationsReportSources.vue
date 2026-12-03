<template>
  <ContentCard :title="t('archiveData.analysis.sources')">
    <ContentLoadError v-if="error" :message="error" @retry="load(requestedPage)"/>
    <v-progress-linear v-if="loading" indeterminate :aria-label="t('archiveData.analysis.sources')"/>
    <AnalyticsTable v-if="page?.items.length" :label="t('archiveData.analysis.sources')" density="compact" max-height="25rem">
      <thead><tr><th scope="col">{{ t('archives.session') }}</th><th scope="col">{{ t('archives.room') }}</th>
        <th scope="col">{{ t('archives.started') }}</th><th scope="col">{{ t('archiveData.analysis.range') }}</th></tr></thead>
      <tbody><tr v-for="source in page.items" :key="source.sessionId">
        <th scope="row"><router-link :to="{path: '/analytics', query: {sessionId: source.sessionId, fromMs: source.fromMs, toMs: source.toMs, sourceReport: report.reportId}}">
          {{ t('archiveData.analysis.openSession') }}</router-link></th>
        <td><OperationsRoomBadge :room="roomIdentity(source.roomId)"/></td>
        <td>{{ reportingTime(source.startedAtUtc, locale, report.timeZone) }}</td>
        <td>{{ formatDuration(source.fromMs, true) }} – {{ formatDuration(source.toMs, true) }}</td>
      </tr></tbody>
    </AnalyticsTable>
    <p v-else-if="page && !loading && !error" class="text-body-2 text-medium-emphasis">{{ t('archiveData.analysis.sourcesEmpty') }}</p>
    <template v-if="page && page.total > 0" #actions>
      <span class="me-auto text-caption">{{ formatNumber(page.total) }}</span>
      <v-btn icon="mdi-chevron-left" variant="text" size="small" :aria-label="t('operationsAnalytics.previousPage')"
             :disabled="loading || page.page <= 1" @click="load(page.page - 1)"/>
      <v-btn icon="mdi-chevron-right" variant="text" size="small" :aria-label="t('operationsAnalytics.nextPage')"
             :disabled="loading || page.nextPage == null" @click="load(page.nextPage ?? page.page)"/>
    </template>
  </ContentCard>
</template>
<script setup lang="ts">
import { onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import AnalyticsTable from '@/components/analytics/AnalyticsTable.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import type { OperationsAnalyticsReport, OperationsAnalyticsSources } from '@/models/operationsAnalytics'
import { formatDuration, formatNumber } from '@/utilities/format'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { reportingTime, type OperationsRoomIdentity } from './reportDisplay'
const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t, locale } = useI18n()
const page = shallowRef<OperationsAnalyticsSources>()
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
async function load(number: number): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  loading.value = true
  error.value = ''
  requestedPage.value = number
  try
  {
    const result = await OperationsAnalyticsAPI.sources(props.report.reportId, number, signal)
    if (!signal.aborted) { page.value = result }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}
watch(() => props.report.reportId, () => { page.value = undefined; void load(1) }, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>
