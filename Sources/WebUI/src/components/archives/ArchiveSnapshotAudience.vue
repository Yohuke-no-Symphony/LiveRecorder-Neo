<template>
  <ContentCard v-if="allowed" :title="t('archiveData.audience')">
    <ContentLoadError v-if="error" :message="error" @retry="load(requestedPage)"/>
    <v-progress-linear v-if="loading && page" indeterminate :aria-label="t('archiveData.audience')"/>
    <AnalyticsTable v-if="page?.items.length || loading && !page" :label="t('archiveData.audience')" :aria-busy="loading"
                    density="compact" max-height="25rem">
      <thead><tr><th scope="col">{{ t(kind === 'guards' ? 'archiveData.viewer' : 'archiveData.uid') }}</th>
        <th scope="col">{{ t(kind === 'guards' ? 'operationsAnalytics.guards.level' : 'archiveData.medalLevel') }}</th>
        <th v-if="kind === 'guards'" scope="col">{{ t('operationsAnalytics.guards.accompanyDays') }}</th>
      </tr></thead>
      <tbody v-if="!page" aria-hidden="true">
        <tr v-for="row in 5" :key="row">
          <th><span class="d-inline-flex align-center ga-2"><SkeletonBlock width="28px" height="28px" rounded="50%"/><SkeletonBlock width="5em"/></span></th>
          <td><SkeletonBlock width="3em"/></td>
          <td v-if="kind === 'guards'"><SkeletonBlock width="4em"/></td>
        </tr>
      </tbody>
      <tbody v-else><tr v-for="item in page.items" :key="item.uid">
        <th scope="row" class="analytics-table-user"><AnalyticsUserIdentity :user-id="item.uid" :user-name="item.userName ?? ''"
            :avatar-url="item.avatarUrl" :show-uid="kind === 'medals'" :hide-uid-copy="kind === 'guards'"/></th>
        <td>{{ kind === 'guards' ? guardLevelName(item.guardLevel) || '—' : archiveMetricValue(item.medalLevel) }}</td>
        <td v-if="kind === 'guards'">{{ archiveMetricValue(item.accompanyDays) }}</td>
      </tr></tbody>
    </AnalyticsTable>
    <p v-else-if="page && !loading" class="text-body-2 text-medium-emphasis">{{ t('archiveData.audienceEmpty') }}</p>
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
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import AnalyticsTable from '@/components/analytics/AnalyticsTable.vue'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import type { ArchivePage, ArchiveSnapshotAudience } from '@/models/archiveSnapshots'
import { PERMISSIONS } from '@/models/auth'
import { useAuthStore } from '@/stores/auth'
import { guardLevelName } from '@/utilities/eventPresentation'
import { formatNumber } from '@/utilities/format'
import { archiveMetricValue } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string; snapshotId: string; kind: 'guards' | 'medals' }>()
const { t } = useI18n()
const auth = useAuthStore()
const allowed = computed(() => auth.hasPermission(PERMISSIONS.viewArchiveSnapshots) && auth.hasPermission(PERMISSIONS.viewArchiveSnapshotAudience))
const page = shallowRef<ArchivePage<ArchiveSnapshotAudience>>()
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
async function load(number: number): Promise<void>
{
  controller?.abort()
  if (!allowed.value) { return }
  controller = new AbortController()
  const { signal } = controller
  loading.value = true
  error.value = ''
  requestedPage.value = number
  try
  {
    const result = await ArchiveSnapshotsAPI.audience(props.streamerId, props.snapshotId, props.kind, number, signal)
    if (!signal.aborted) { page.value = result }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}
watch([() => props.streamerId, () => props.snapshotId, () => props.kind, allowed], () =>
{ page.value = undefined; void load(1) }, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>
