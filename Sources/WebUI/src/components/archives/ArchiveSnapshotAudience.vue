<template>
  <ContentCard v-if="allowed" :title="t('archiveData.audience')">
    <ContentLoadError v-if="error" :message="error" @retry="load"/>
    <v-data-table-server v-else v-model:page="requestedPage" v-model:items-per-page="pageSize" v-model:sort-by="sortBy"
                         class="audience-table" density="compact" fixed-header :mobile="false"
                         :aria-label="t('archiveData.audience')" :aria-busy="loading" :loading="loading"
                         :headers="headers" :items="page?.items ?? []" :items-length="page?.total ?? 0" item-value="uid"
                         :no-data-text="t('archiveData.audienceEmpty')">
      <template v-if="loading && !page" #body>
        <tr v-for="row in 5" :key="row" aria-hidden="true">
          <td><span class="d-inline-flex align-center ga-2"><SkeletonBlock width="28px" height="28px" rounded="50%"/><SkeletonBlock width="5em"/></span></td>
          <td><SkeletonBlock width="3em"/></td>
          <td v-if="kind === 'guards'"><SkeletonBlock width="4em"/></td>
        </tr>
      </template>
      <template #[`item.${identityKey}`]="{ item }">
        <AnalyticsUserIdentity :user-id="item.uid" :user-name="item.userName ?? ''" :avatar-url="item.avatarUrl"
                               :show-uid="kind === 'medals'" :hide-uid-copy="kind === 'guards'"/>
      </template>
      <template #item.guardLevel="{ item }">{{ guardLevelName(item.guardLevel) || '—' }}</template>
      <template #item.accompanyDays="{ item }">{{ archiveMetricValue(item.accompanyDays) }}</template>
      <template #item.medalLevel="{ item }">{{ archiveMetricValue(item.medalLevel) }}</template>
    </v-data-table-server>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import type { ArchivePage, ArchiveSnapshotAudience } from '@/models/archiveSnapshots'
import { PERMISSIONS } from '@/models/auth'
import { useAuthStore } from '@/stores/auth'
import { guardLevelName } from '@/utilities/eventPresentation'
import { archiveMetricValue } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string; snapshotId: string; kind: 'guards' | 'medals' }>()
const { t } = useI18n()
const auth = useAuthStore()
const allowed = computed(() => auth.hasPermission(PERMISSIONS.viewLiveArchives))
const identityKey = computed(() => props.kind === 'guards' ? 'userName' : 'uid')
const headers = computed(() => {
  const viewer = { key: identityKey.value, title: t(props.kind === 'guards' ? 'archiveData.viewer' : 'archiveData.uid'),
    cellProps: { tag: 'th', scope: 'row', class: 'text-start font-weight-regular' } }
  return props.kind === 'guards' ? [viewer,
    { key: 'guardLevel', title: t('operationsAnalytics.guards.level') },
    { key: 'accompanyDays', title: t('operationsAnalytics.guards.accompanyDays'), align: 'end' as const },
  ] : [viewer, { key: 'medalLevel', title: t('archiveData.medalLevel'), align: 'end' as const }]
})
type SortItem = { key: string; order?: 'asc' | 'desc' | boolean }
const sortBy = ref<readonly SortItem[]>([])
const page = shallowRef<ArchivePage<ArchiveSnapshotAudience>>()
const requestedPage = ref(1)
const pageSize = ref(10)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
async function load(): Promise<void>
{
  controller?.abort()
  if (!allowed.value) { return }
  controller = new AbortController()
  const { signal } = controller
  loading.value = true
  error.value = ''
  try
  {
    const sort = sortBy.value[0]
    const result = await ArchiveSnapshotsAPI.audience(props.streamerId, props.snapshotId, {
      kind: props.kind, page: requestedPage.value, pageSize: pageSize.value,
      sortBy: sort?.key, sortOrder: sort?.order === 'asc' || sort?.order === 'desc' ? sort.order : undefined,
    }, signal)
    if (!signal.aborted) { page.value = result }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}
const scope = computed(() => [props.streamerId, props.snapshotId, props.kind, allowed.value] as const)
watch(scope, () =>
{
  page.value = undefined
  sortBy.value = []
  requestedPage.value = 1
})
watch([scope, requestedPage, pageSize, sortBy], load, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>

<style scoped>
.audience-table :deep(.v-table__wrapper) {
  max-height: 25rem;
}
</style>
