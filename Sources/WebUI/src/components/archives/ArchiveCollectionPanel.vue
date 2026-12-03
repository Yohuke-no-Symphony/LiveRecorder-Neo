<template>
  <ContentCard v-if="allowed" :title="title" :title-id="titleId">
    <div class="form-stack">
      <p class="text-body-2 text-medium-emphasis">{{ t('archiveData.collectionHint') }}</p>
      <v-alert v-if="error" type="error" role="alert">{{ error }}
        <v-btn variant="text" size="small" :disabled="busy" @click="load">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-progress-linear v-if="loading && !state" indeterminate :aria-label="t('archiveData.collection')"/>
      <div class="table-toolbar">
        <v-btn v-for="kind in ARCHIVE_SNAPSHOT_KINDS" :key="kind" variant="tonal" size="small" :disabled="busy || !canRefresh(kind)"
               @click="refresh(kind)">{{ t('archiveData.refresh') }} · {{ t('archiveData.kinds.' + kind) }}</v-btn>
      </div>
      <p v-if="queued" class="text-body-2" role="status">{{ t('archiveData.queued') }}</p>
      <OperationsDataTable v-if="rows.length" :label="t('archiveData.collection')" :headers="headers" :rows="rows" :text-columns="[1, 2, 3, 4]"/>
    </div>
    <template #actions>
      <v-btn variant="text" :disabled="busy" @click="emit('close')">{{ t('views.common.close') }}</v-btn>
    </template>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsDataTable from '@/components/operationsAnalytics/OperationsDataTable.vue'
import { usePolling } from '@/composables/usePolling'
import { formatDate } from '@/utilities/format'
import { ARCHIVE_SNAPSHOT_KINDS, type ArchiveCollectionStatus, type ArchiveSnapshotKind } from '@/models/archiveSnapshots'
import { PERMISSIONS } from '@/models/auth'
import { useAuthStore } from '@/stores/auth'
import { archiveStatusLabel } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string; title: string; titleId: string }>()
const emit = defineEmits<{ close: []; busy: [active: boolean] }>()
const { t } = useI18n()
const auth = useAuthStore()
const allowed = computed(() => auth.hasPermission(PERMISSIONS.manageArchiveCollection))
const state = shallowRef<ArchiveCollectionStatus>()
const loading = ref(false)
const busy = ref(false)
const error = ref('')
const queued = ref(false)
const lifetime = new AbortController()
let controller: AbortController | undefined
const headers = computed(() => [t('archives.tabs'), t('archiveData.status'), t('archiveData.observed'), t('views.targets.nextCollection'), t('views.targets.collectionError')])
const rows = computed(() => (state.value?.jobs ?? []).map(job =>
{
  const title = job.kind === 'VideoDirectory' ? t('views.targets.videoCatalog') : job.kind === 'VideoStatistics'
    ? t('views.targets.videoStatistics') : t('archiveData.kinds.' + job.kind.toLowerCase())
  const status = job.status === 'Idle' ? t('views.targets.collectionIdle') : job.status === 'Disabled'
    ? t('views.targets.collectionDisabled') : archiveStatusLabel(job.status)
  return [title, status, formatDate(job.observedAtUtc), formatDate(job.dueAtUtc), job.error || '—']
}))

function canRefresh(kind: ArchiveSnapshotKind): boolean
{
  const matching = kind === 'videos' ? 'videodirectory' : kind
  return state.value?.enabled === true && state.value.jobs.some(job => job.kind.toLowerCase() === matching && job.status !== 'Disabled')
}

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
    const result = await ArchiveSnapshotsAPI.collection(props.streamerId, signal)
    if (!signal.aborted) { state.value = result }
  }
  catch (cause)
  {
    if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  }
  finally { if (!signal.aborted) { loading.value = false } }
}

async function refresh(kind: ArchiveSnapshotKind): Promise<void>
{
  if (busy.value || !allowed.value || !canRefresh(kind)) { return }
  busy.value = true
  queued.value = false
  error.value = ''
  const id = props.streamerId
  try
  {
    await ArchiveSnapshotsAPI.refresh(id, kind, lifetime.signal)
    if (!lifetime.signal.aborted && id === props.streamerId && allowed.value) { queued.value = true; await load() }
  }
  catch (cause)
  {
    if (!lifetime.signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  }
  finally { busy.value = false }
}

watch([() => props.streamerId, allowed], () => { state.value = undefined; queued.value = false; void load() }, { immediate: true })
watch(busy, active => emit('busy', active))
usePolling(async () => { if (!busy.value && !loading.value && !error.value) { await load() } }, 5000, false)
onScopeDispose(() => { controller?.abort(); lifetime.abort(); emit('busy', false) })
</script>
