<template>
  <ContentCard v-if="allowed" :title="title" :title-id="titleId">
    <template #header-actions>
      <v-menu location="bottom end">
        <template #activator="{ props: menuProps }">
          <v-btn v-bind="menuProps" color="primary" variant="tonal" size="small" type="button"
                 prepend-icon="mdi-playlist-play" append-icon="mdi-menu-down" :loading="busy"
                 :disabled="busy || !enabledKinds.length">
            {{ t('archiveData.refresh') }}
          </v-btn>
        </template>
        <v-list density="compact" :aria-label="t('archiveData.refresh')">
          <v-list-item v-for="kind in ARCHIVE_SNAPSHOT_KINDS" :key="kind" :title="t('archiveData.kinds.' + kind)"
                       :prepend-icon="kindIcons[kind]" :disabled="busy || !enabledKinds.includes(kind)" @click="refresh(kind)"/>
        </v-list>
      </v-menu>
    </template>
    <div class="d-flex flex-column ga-3">
      <v-alert v-if="error" type="error" variant="tonal" density="compact" role="alert">
        {{ error }}
        <template #append>
          <v-btn variant="text" size="small" :disabled="busy || loading" @click="load">{{ t('taskHistory.refresh') }}</v-btn>
        </template>
      </v-alert>
      <v-alert v-if="queuedKind" type="success" variant="tonal" density="compact" role="status">
        {{ t('archiveData.queued', { kind: t('archiveData.kinds.' + queuedKind) }) }}
      </v-alert>
      <v-progress-linear v-if="loading && !state" indeterminate :aria-label="t('archiveData.collection')"/>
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
const queuedKind = ref<ArchiveSnapshotKind>()
const kindIcons = {
  followers: 'mdi-account-multiple-outline',
  medals: 'mdi-medal-outline',
  guards: 'mdi-shield-star-outline',
  videos: 'mdi-video-outline',
} satisfies Record<ArchiveSnapshotKind, string>
const enabledKinds = computed(() => ARCHIVE_SNAPSHOT_KINDS.filter(canRefresh))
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
  queuedKind.value = undefined
  error.value = ''
  const id = props.streamerId
  try
  {
    await ArchiveSnapshotsAPI.refresh(id, kind, lifetime.signal)
    if (!lifetime.signal.aborted && id === props.streamerId && allowed.value)
    {
      queuedKind.value = kind
      await load()
    }
  }
  catch (cause)
  {
    if (!lifetime.signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  }
  finally { busy.value = false }
}

watch([() => props.streamerId, allowed], () => { state.value = undefined; queuedKind.value = undefined; void load() }, { immediate: true })
watch(busy, active => emit('busy', active))
usePolling(async () => { if (!busy.value && !loading.value && !error.value) { await load() } }, 5000, false)
onScopeDispose(() => { controller?.abort(); lifetime.abort(); emit('busy', false) })
</script>
