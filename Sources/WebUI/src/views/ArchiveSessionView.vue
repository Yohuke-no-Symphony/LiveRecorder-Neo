<template>
  <PageHeader :title="session?.title || t('archives.session')">
    <v-btn v-if="session" variant="text" prepend-icon="mdi-arrow-left" :to="streamerRoute">{{ t('archives.back') }}</v-btn>
    <v-btn v-if="canPlay && session" variant="outlined" prepend-icon="mdi-play-outline" :to="`/sessions/${session.id}`">
      {{ t('shell.nav.playRecording') }}
    </v-btn>
    <v-btn v-if="session && auth.canViewAnalytics && hasArchive" variant="outlined" prepend-icon="mdi-chart-timeline-variant"
           aria-haspopup="dialog" @click="openAnalysis">{{ t('shell.nav.analytics') }}</v-btn>
    <v-btn v-if="sourceReportId && auth.canViewOperationsAnalytics" variant="text"
           :to="{path: '/operations-analytics', query: {report: sourceReportId}}">{{ t('archiveData.analysis.returnReport') }}</v-btn>
    <v-btn v-if="session && auth.canViewLiveArchives && hasArchive" variant="outlined" prepend-icon="mdi-download-outline"
           :loading="downloading" @click="download">{{ t('archives.download') }}</v-btn>
    <v-btn v-if="auth.canPurgeLiveArchives && canPurge" variant="text" color="error" prepend-icon="mdi-trash-can-outline"
           @click="confirmOpen = true">{{ t('components.library.moveToTrash') }}</v-btn>
  </PageHeader>
  <ContentLoadError v-if="detailError" :message="detailError" @retry="loadSession"/>
  <ArchiveSessionLoading v-else-if="!session"/>
  <template v-else>
    <p class="muted mb-4">{{ session.roomId }} · {{ formatDate(session.startedAtUtc) }} · {{ t(`archives.media.${session.mediaState}`) }}</p>
    <v-alert v-if="downloadError" type="error" variant="tonal" class="mb-4">{{ downloadError }}</v-alert>
    <v-alert v-if="session.archiveState === 'Missing'" type="warning" variant="tonal">{{ t('archives.eventsMissing') }}</v-alert>
    <ArchiveEventList v-else :key="session.id" :session="session" :can-play="canPlay" :playable-ranges="playbackRanges"/>
  </template>
  <ArchiveSessionAnalyticsDialog v-model="analysis" :trigger="analysisTrigger" :initial-range="sourceRange"/>
  <ConfirmDialog v-model="confirmOpen" :title="t('components.library.moveToTrash')" :message="t('archives.trashConfirm', {count: 1})"
                 :action-label="t('components.library.moveToTrash')" :busy="purging" :error="purgeError" danger @confirm="purge"/>
</template>

<script setup lang="ts">
import {computed, onScopeDispose, ref, shallowRef, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute, useRouter} from 'vue-router'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useAuthStore} from '@/stores/auth'
import {useAction} from '@/composables/useAction'
import {useSessionPlayableRanges} from '@/composables/useSessionPlayableRanges'
import {saveDownloadedFile} from '@/utilities/downloadFile'
import {formatDate} from '@/utilities/format'
import {isOperationsReportId} from '@/utilities/operationsReportLink'
import type {AnalyticsRange} from '@/models/analyticsRange'
import type {LiveArchiveSession} from '@/models/liveArchive'
import PageHeader from '@/components/common/PageHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import ArchiveEventList from '@/components/archives/ArchiveEventList.vue'
import ArchiveSessionLoading from '@/components/archives/ArchiveSessionLoading.vue'
import ArchiveSessionAnalyticsDialog from '@/components/archives/ArchiveSessionAnalyticsDialog.vue'

const {t} = useI18n()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const session = ref<LiveArchiveSession>()
const analysis = shallowRef<LiveArchiveSession>()
const analysisTrigger = shallowRef<HTMLElement>()
const sourceReportId = computed(() => {
  const id = route.query.sourceReport
  return typeof id === 'string' && isOperationsReportId(id) ? id : undefined
})
const sourceRange = computed<AnalyticsRange | undefined>(() => {
  const {fromMs, toMs} = route.query
  if (typeof fromMs !== 'string' || !fromMs.trim() || typeof toMs !== 'string' || !toMs.trim()) { return }
  const from = Number(fromMs)
  const to = Number(toMs)
  if (Number.isFinite(from) && Number.isFinite(to) && from >= 0 && to > from) { return {fromMs: from, toMs: to} }
})
const detailError = ref('')
const confirmOpen = ref(false)
const mediaAvailable = computed(() => auth.canViewRecordings && session.value?.mediaState === 'Available')
const playbackRanges = useSessionPlayableRanges(() => session.value?.id, mediaAvailable, session)
const canPlay = computed(() => mediaAvailable.value && playbackRanges.value.length > 0)
const hasArchive = computed(() => session.value?.archiveState === 'Available' || session.value?.archiveState === 'Legacy')
const canPurge = computed(() => Boolean(session.value?.endedAtUtc && (hasArchive.value || session.value.archiveState === 'Missing')))
const streamerRoute = computed(() => ({name: 'archive-streamer-live', params: {streamerId: session.value?.streamerId ?? ''}}))
const {busy: purging, error: purgeError, run: runPurge} = useAction()
const {busy: downloading, error: downloadError, run: runDownload} = useAction()
let detailRequest: AbortController | undefined
let downloadRequest: AbortController | undefined

function openAnalysis(event: MouseEvent): void {
  analysisTrigger.value = event.currentTarget as HTMLElement
  analysis.value = session.value
}

async function loadSession(): Promise<void> {
  detailRequest?.abort()
  downloadRequest?.abort()
  detailRequest = new AbortController()
  const signal = detailRequest.signal
  detailError.value = ''
  downloadError.value = ''
  confirmOpen.value = false
  purgeError.value = ''
  session.value = undefined
  analysis.value = undefined
  try {
    const result = await LiveArchiveAPI.session(String(route.params.id), signal)
    if (!signal.aborted) {
      session.value = result
    }
  } catch (value) {
    if (!signal.aborted) {
      detailError.value = value instanceof Error ? value.message : t('components.common.operationFailed')
    }
  }
}

async function download(): Promise<void> {
  const current = session.value
  if (!current) { return }
  downloadRequest = new AbortController()
  const signal = downloadRequest.signal
  await runDownload(async () => {
    const file = await LiveArchiveAPI.download(current.id, signal)
    if (!signal.aborted) { saveDownloadedFile(file) }
  })
}

async function purge(): Promise<void> {
  const current = session.value
  if (!current) { return }
  await runPurge(async () => {
    await LiveArchiveAPI.trash(current.id)
    if (session.value?.id === current.id) {
      confirmOpen.value = false
      await router.replace(streamerRoute.value)
    }
  })
}

watch(() => route.params.id, () => { void loadSession() }, {immediate: true})
onScopeDispose(() => {
  detailRequest?.abort()
  downloadRequest?.abort()
})
</script>
