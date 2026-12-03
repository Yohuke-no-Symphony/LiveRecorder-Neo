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
          <v-list-item v-for="kind in refreshKinds" :key="kind" :title="refreshTitle(kind)"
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
        {{ t('archiveData.queued', { kind: refreshTitle(queuedKind) }) }}
      </v-alert>
      <p class="text-body-2 text-medium-emphasis">{{ t('archiveData.automaticHint') }}</p>
      <v-progress-linear v-if="loading && !state" indeterminate :aria-label="t('archiveData.collection')"/>
      <AnalyticsTable v-if="state?.jobs.length" :label="t('archiveData.collection')" density="compact" max-height="25rem">
        <thead>
          <tr><th v-for="header in headers" :key="header" scope="col">{{ header }}</th></tr>
        </thead>
        <tbody>
          <tr v-for="job in state.jobs" :key="job.kind" :data-collection-kind="job.kind">
            <th scope="row">{{ jobTitle(job.kind) }}</th>
            <td>
              <v-switch :model-value="changingKind === job.kind ? automaticDraft : job.automaticEnabled" :disabled="busy" :loading="changingKind === job.kind"
                        :aria-label="t('archiveData.automaticFor', { kind: jobTitle(job.kind) })" color="primary"
                        density="compact" hide-details inset @update:model-value="setAutomatic(job.kind, Boolean($event))"/>
            </td>
            <td>{{ jobStatus(job.status) }}</td>
            <td>{{ formatDate(job.observedAtUtc) }}</td>
            <td>{{ formatDate(job.dueAtUtc) }}</td>
            <td>{{ job.error || '—' }}</td>
          </tr>
        </tbody>
      </AnalyticsTable>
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
import AnalyticsTable from '@/components/analytics/AnalyticsTable.vue'
import { usePolling } from '@/composables/usePolling'
import { formatDate } from '@/utilities/format'
import { ARCHIVE_SNAPSHOT_KINDS, type ArchiveCollectionStatus, type ArchiveRefreshKind } from '@/models/archiveSnapshots'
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
const queuedKind = ref<ArchiveRefreshKind>()
const changingKind = ref('')
const automaticDraft = ref(false)
const refreshKinds: readonly ArchiveRefreshKind[] = [...ARCHIVE_SNAPSHOT_KINDS, 'VideoStatistics']
const kindIcons = {
  followers: 'mdi-account-multiple-outline',
  medals: 'mdi-medal-outline',
  guards: 'mdi-shield-star-outline',
  videos: 'mdi-video-outline',
  VideoStatistics: 'mdi-chart-box-outline',
} satisfies Record<ArchiveRefreshKind, string>
const enabledKinds = computed(() => refreshKinds.filter(canRefresh))
let controller: AbortController | undefined
let actionController: AbortController | undefined
const headers = computed(() => [t('archives.tabs'), t('archiveData.automatic'), t('archiveData.status'), t('archiveData.observed'), t('views.targets.nextCollection'), t('views.targets.collectionError')])

function jobTitle(kind: string): string
{
  return kind === 'VideoDirectory' ? t('views.targets.videoCatalog') : kind === 'VideoStatistics'
    ? t('views.targets.videoStatistics') : t('archiveData.kinds.' + kind.toLowerCase())
}

function jobStatus(status: string): string
{
  return status === 'Idle' ? t('views.targets.collectionIdle') : status === 'Disabled'
    ? t('views.targets.collectionDisabled') : archiveStatusLabel(status)
}

function refreshTitle(kind: ArchiveRefreshKind): string
{
  return kind === 'VideoStatistics' ? t('views.targets.videoStatistics') : t('archiveData.kinds.' + kind)
}

function canRefresh(kind: ArchiveRefreshKind): boolean
{
  const matching = kind === 'videos' ? 'videodirectory' : kind.toLowerCase()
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

async function setAutomatic(kind: string, enabled: boolean): Promise<void>
{
  if (busy.value || !allowed.value || !state.value?.jobs.some(job => job.kind === kind)) { return }
  busy.value = true
  automaticDraft.value = enabled
  changingKind.value = kind
  error.value = ''
  queuedKind.value = undefined
  controller?.abort()
  loading.value = false
  actionController = new AbortController()
  const { signal } = actionController
  const id = props.streamerId
  try
  {
    const result = await ArchiveSnapshotsAPI.setAutomaticCollection(id, kind, enabled, signal)
    if (!signal.aborted && id === props.streamerId && allowed.value) { state.value = result }
  }
  catch (cause)
  {
    if (!signal.aborted && id === props.streamerId) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  }
  finally
  {
    if (!signal.aborted) { busy.value = false; changingKind.value = '' }
  }
}

async function refresh(kind: ArchiveRefreshKind): Promise<void>
{
  if (busy.value || !allowed.value || !canRefresh(kind)) { return }
  busy.value = true
  queuedKind.value = undefined
  error.value = ''
  controller?.abort()
  loading.value = false
  actionController = new AbortController()
  const { signal } = actionController
  const id = props.streamerId
  try
  {
    await ArchiveSnapshotsAPI.refresh(id, kind, signal)
    if (!signal.aborted && id === props.streamerId && allowed.value)
    {
      queuedKind.value = kind
      await load()
    }
  }
  catch (cause)
  {
    if (!signal.aborted && id === props.streamerId) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  }
  finally { if (!signal.aborted) { busy.value = false } }
}

watch([() => props.streamerId, allowed], () =>
{
  actionController?.abort()
  busy.value = loading.value = false
  changingKind.value = ''
  state.value = undefined
  queuedKind.value = undefined
  void load()
}, { immediate: true })
watch(busy, active => emit('busy', active))
usePolling(async () => { if (!busy.value && !loading.value && !error.value) { await load() } }, 5000, false)
onScopeDispose(() => { controller?.abort(); actionController?.abort(); emit('busy', false) })
</script>
