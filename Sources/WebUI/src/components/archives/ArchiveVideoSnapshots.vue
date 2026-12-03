<template>
  <div v-if="canReadArchives" class="form-stack">
    <ContentCard :title="t('archiveData.videos')">
      <template #header-actions>
        <div v-if="page?.observedAtUtc" class="directory-scope text-caption text-medium-emphasis">
          <span>{{ t('archiveData.observed') }} <time :datetime="page.observedAtUtc">{{ time(page.observedAtUtc) }}</time></span>
          <span v-if="page.fromUtc !== undefined">{{ t('archiveData.directoryScope') }}
            <time v-if="page.fromUtc" :datetime="page.fromUtc">{{ time(page.fromUtc) }}</time>
            <template v-else>{{ t('archiveData.allVideos') }}</template>
          </span>
        </div>
        <ArchiveCleanupDialog v-if="auth.canPurgeLiveArchives" kind="videos" :streamer-id="streamerId" :streamer-name="streamerName" @cleaned="afterCleanup"/>
      </template>
      <form ref="searchForm" class="filter-bar" @submit.prevent="submitSearch">
        <v-text-field :model-value="searchText" :label="t('archiveData.searchVideo')" prepend-inner-icon="mdi-magnify"
                      hide-details density="compact" clearable @update:model-value="updateSearch"/>
        <v-btn type="submit" variant="tonal">{{ t(isBvid ? 'archives.open' : 'archiveData.search') }}</v-btn>
      </form>
      <ContentLoadError v-if="error" :message="error" @retry="load(requestedPage)"/>
      <ArchiveVideoGridLoading v-if="loading && !page"/>
      <v-progress-linear v-else-if="loading" indeterminate :aria-label="t('archiveData.videos')"/>
      <p v-if="page && !['Complete', 'Completed'].includes(page.status)" class="text-body-2 text-medium-emphasis mb-3">{{ archiveStatusLabel(page.status) }}</p>
      <p v-if="page?.directoryComplete === false && page.status !== 'Partial'" class="text-body-2 text-medium-emphasis mb-3">{{ archiveStatusLabel('Partial') }}</p>
      <ul v-if="page?.items.length" class="media-grid archive-video-grid" role="list" :aria-label="t('archiveData.videos')">
        <li v-for="video in page.items" :key="video.bvid">
          <ArchiveVideoCard :video="video" :selected="detailOpen && bvid === video.bvid" @select="selectVideo"/>
        </li>
      </ul>
      <p v-else-if="page && !loading && !error" class="text-body-2 text-medium-emphasis">{{ t(titleQuery ? 'archiveData.noMatchingVideos' : 'archiveData.empty') }}</p>
      <template v-if="page && page.total > 0" #actions>
        <span class="me-auto text-caption" aria-live="polite">{{ formatNumber(page.total) }}</span>
        <v-btn icon="mdi-chevron-left" variant="text" size="small" :aria-label="t('operationsAnalytics.previousPage')"
               :disabled="loading || page.page <= 1" @click="load(page.page - 1)"/>
        <v-btn icon="mdi-chevron-right" variant="text" size="small" :aria-label="t('operationsAnalytics.nextPage')"
               :disabled="loading || page.nextPage == null" @click="load(page.nextPage ?? page.page)"/>
      </template>
    </ContentCard>
    <p class="text-body-2 text-medium-emphasis">{{ t('archiveData.selectVideo') }}</p>
    <v-dialog :model-value="detailOpen" class="video-detail-dialog" :max-width="showComments ? 1440 : 960"
              :height="showComments ? 'calc(100dvh - 48px)' : undefined"
              :max-height="showComments ? undefined : 'calc(100dvh - 72px)'" scrollable
              :aria-labelledby="videoTitle ? `${titleId} ${bvidId}` : titleId"
              @update:model-value="!$event && closeVideo()" @after-leave="restoreFocus">
      <v-card class="video-detail">
        <CardHeader :title="videoTitle || bvid" :title-id="titleId" class="video-detail-header">
          <template v-if="videoTitle" #suffix><span :id="bvidId" class="text-body-2 text-medium-emphasis">{{ bvid }}</span></template>
          <template #actions>
            <v-tabs v-if="canReadArchives" v-model="detailTab" class="video-detail-tabs" density="compact">
              <v-tab value="metrics">{{ t('archiveData.metric') }}</v-tab>
              <v-tab value="comments">{{ t('archiveData.comments.tab') }}</v-tab>
            </v-tabs>
            <v-btn class="video-detail-close" type="button" icon="mdi-close" size="small" variant="text"
                   :aria-label="t('views.common.close')" @click="closeVideo"/>
          </template>
        </CardHeader>
        <v-card-text :key="`${bvid}:${detailTab}`" class="video-detail-body">
          <template v-if="detailOpen">
            <ArchiveVideoComments v-if="showComments" :key="bvid" :streamer-id="streamerId" :bvid="bvid"/>
            <ArchiveSnapshotHistory v-else :key="bvid" :streamer-id="streamerId" kind="videos" :bvid="bvid" embedded/>
          </template>
        </v-card-text>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, useId, watch } from 'vue'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
import ArchiveCleanupDialog from './ArchiveCleanupDialog.vue'
import ArchiveVideoComments from './ArchiveVideoComments.vue'
import { useI18n } from 'vue-i18n'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import type { ArchiveVideoDirectory } from '@/models/archiveSnapshots'
import { formatDate as time, formatNumber } from '@/utilities/format'
import ArchiveSnapshotHistory from './ArchiveSnapshotHistory.vue'
import ArchiveVideoCard from './ArchiveVideoCard.vue'
import ArchiveVideoGridLoading from './ArchiveVideoGridLoading.vue'
import { archiveStatusLabel } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string; streamerName?: string }>()
const { t } = useI18n()
const auth = useAuthStore()
const canReadArchives = computed(() => auth.hasPermission(PERMISSIONS.viewLiveArchives))
const detailTab = ref<'metrics' | 'comments'>('metrics')
const showComments = computed(() => canReadArchives.value && detailTab.value === 'comments')
const detailOpen = ref(false)
const titleId = useId()
const bvidId = useId()
const page = shallowRef<ArchiveVideoDirectory>()
const bvid = ref('')
const videoTitle = ref('')
const searchText = ref('')
const titleQuery = ref('')
const searchForm = ref<HTMLFormElement>()
let returnFocus: HTMLElement | null = null
const isBvid = computed(() => /^BV[0-9A-Za-z]{10}$/.test(searchText.value.trim()))
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
let titleController: AbortController | undefined
function submitSearch(): void
{
  const term = searchText.value.trim()
  if (isBvid.value) { selectVideo(term); return }
  if (titleQuery.value !== term) { page.value = undefined }
  titleQuery.value = term
  void load(1)
}
function updateSearch(value: string | null): void
{
  searchText.value = value ?? ''
  if (!searchText.value && titleQuery.value) { submitSearch() }
}
function selectVideo(id: string, button?: HTMLButtonElement): void
{
  titleController?.abort()
  returnFocus = button ?? searchForm.value?.querySelector('input') ?? null
  bvid.value = id
  videoTitle.value = page.value?.items.find(video => video.bvid === id)?.title ?? ''
  detailTab.value = 'metrics'
  detailOpen.value = true
  if (!videoTitle.value) { void loadVideoTitle(id) }
}
async function loadVideoTitle(id: string): Promise<void>
{
  titleController = new AbortController()
  const { signal } = titleController
  const result = await ArchiveSnapshotsAPI.video(props.streamerId, id, signal).catch(() => undefined)
  if (!signal.aborted && result) { videoTitle.value = result.title }
}
function afterCleanup(): void {
  closeVideo()
  page.value = undefined
  void load(1)
}
function closeVideo(): void
{
  titleController?.abort()
  detailOpen.value = false
}
function restoreFocus(): void
{
  if (detailOpen.value) { return }
  const target = returnFocus?.isConnected ? returnFocus : searchForm.value?.querySelector('input')
  target?.focus({ preventScroll: true })
  returnFocus = null
}
async function load(number: number): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  requestedPage.value = number
  loading.value = true
  error.value = ''
  try
  {
    const result = await ArchiveSnapshotsAPI.videos(props.streamerId, number, titleQuery.value, signal)
    if (!signal.aborted) { page.value = result }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}
watch([() => props.streamerId, canReadArchives], () => {
  controller?.abort()
  closeVideo()
  page.value = undefined
  searchText.value = titleQuery.value = ''
  if (canReadArchives.value) { void load(1) }
}, { immediate: true })
onScopeDispose(() => {
  controller?.abort()
  titleController?.abort()
})
</script>

<style scoped>
.video-detail-dialog {
  padding-inline-end: 0;
}

.video-detail {
  overflow: hidden;
}

.video-detail-header {
  display: grid;
  grid-template-columns: minmax(0, max-content) auto 1fr;
  justify-content: stretch;
  flex-shrink: 0;
}

.video-detail-header :deep(.card-header-actions) {
  display: contents;
}

.video-detail-tabs {
  width: max-content;
  max-width: 100%;
}

.video-detail-close {
  grid-column: -2 / -1;
  justify-self: end;
}

.video-detail-body {
  min-height: 0;
  padding: 0;
  scrollbar-gutter: stable;
  overflow-y: auto;
  overscroll-behavior: contain;
}

@media (max-width: 600px) {
  .video-detail-header {
    grid-template-columns: minmax(0, 1fr) auto;
  }

  .video-detail-tabs {
    grid-column: 1 / -1;
    grid-row: 2;
  }
}

.directory-scope {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 16px;
}

.archive-video-grid {
  margin: 0;
  padding: 0;
  list-style: none;
}

.archive-video-grid > li {
  min-width: 0;
}
</style>
