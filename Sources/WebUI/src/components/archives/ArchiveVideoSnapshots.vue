<template>
  <div class="form-stack video-directory" :style="bvid ? { paddingBottom: `calc(${dockHeight}px + var(--dock-edge) + env(safe-area-inset-bottom))` } : undefined">
    <ContentCard :title="t('archiveData.videos')">
      <template v-if="page?.observedAtUtc" #header-actions>
        <div class="directory-scope text-caption text-medium-emphasis">
          <span>{{ t('archiveData.observed') }} <time :datetime="page.observedAtUtc">{{ time(page.observedAtUtc) }}</time></span>
          <span v-if="page.fromUtc !== undefined">{{ t('archiveData.directoryScope') }}
            <time v-if="page.fromUtc" :datetime="page.fromUtc">{{ time(page.fromUtc) }}</time>
            <template v-else>{{ t('archiveData.allVideos') }}</template>
          </span>
        </div>
      </template>
      <form ref="searchForm" class="filter-bar" @submit.prevent="submitSearch">
        <v-text-field :model-value="searchText" :label="t('archiveData.searchVideo')" prepend-inner-icon="mdi-magnify"
                      hide-details density="compact" clearable @update:model-value="updateSearch"/>
        <v-btn type="submit" variant="tonal">{{ t(isBvid ? 'archives.open' : 'archiveData.search') }}</v-btn>
      </form>
      <ContentLoadError v-if="error" :message="error" @retry="load(requestedPage)"/>
      <v-progress-linear v-if="loading" indeterminate :aria-label="t('archiveData.videos')"/>
      <p v-if="page && !['Complete', 'Completed'].includes(page.status)" class="text-body-2 text-medium-emphasis mb-3">{{ archiveStatusLabel(page.status) }}</p>
      <p v-if="page?.directoryComplete === false && page.status !== 'Partial'" class="text-body-2 text-medium-emphasis mb-3">{{ archiveStatusLabel('Partial') }}</p>
      <ul v-if="page?.items.length" class="media-grid archive-video-grid" role="list" :aria-label="t('archiveData.videos')">
        <li v-for="video in page.items" :key="video.bvid">
          <ArchiveVideoCard :video="video" :selected="bvid === video.bvid" @select="selectVideo"/>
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
    <section v-if="bvid" ref="historyRegion" class="video-detail-dock" tabindex="-1"
             :aria-label="t('archiveData.videoTrend', { bvid })" @keydown.esc="closeVideo">
      <CardHeader :title="t('archiveData.kinds.videos')">
        <template #suffix><span class="text-body-2 text-medium-emphasis">{{ bvid }}</span></template>
        <template #actions>
          <v-btn type="button" icon="mdi-close" size="small" variant="text" :aria-label="t('views.common.close')" @click="closeVideo"/>
        </template>
      </CardHeader>
      <v-tabs v-if="canReadComments" v-model="detailTab" density="compact">
        <v-tab value="metrics">{{ t('archiveData.metric') }}</v-tab>
        <v-tab value="comments">{{ t('archiveData.comments.tab') }}</v-tab>
      </v-tabs>
      <div ref="historyBody" class="video-detail-body">
        <ArchiveVideoComments v-if="canReadComments && detailTab === 'comments'" :key="'comments:' + streamerId + ':' + bvid" :streamer-id="streamerId" :bvid="bvid"/>
        <ArchiveSnapshotHistory v-else :key="streamerId + ':' + bvid" :streamer-id="streamerId" kind="videos" :bvid="bvid" embedded/>
      </div>
    </section>
    <p v-else class="text-body-2 text-medium-emphasis">{{ t('archiveData.selectVideo') }}</p>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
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
import { archiveStatusLabel } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string }>()
const { t } = useI18n()
const auth = useAuthStore()
const canReadComments = computed(() => auth.hasPermission(PERMISSIONS.viewArchiveSnapshots) && auth.hasPermission(PERMISSIONS.viewArchiveSnapshotAudience))
const detailTab = ref<'metrics' | 'comments'>('metrics')
watch(canReadComments, allowed => { if (!allowed) { detailTab.value = 'metrics' } })
const page = shallowRef<ArchiveVideoDirectory>()
const bvid = ref('')
const searchText = ref('')
const titleQuery = ref('')
const historyRegion = ref<HTMLElement>()
const historyBody = ref<HTMLElement>()
const searchForm = ref<HTMLFormElement>()
const dockHeight = ref(0)
let returnFocus: HTMLElement | null = null
const isBvid = computed(() => /^BV[0-9A-Za-z]{10}$/.test(searchText.value.trim()))
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
function submitSearch(): void
{
  const term = searchText.value.trim()
  if (isBvid.value) { void selectVideo(term); return }
  if (titleQuery.value !== term) { page.value = undefined }
  titleQuery.value = term
  void load(1)
}
function updateSearch(value: string | null): void
{
  searchText.value = value ?? ''
  if (!searchText.value && titleQuery.value) { submitSearch() }
}
async function selectVideo(id: string, button?: HTMLButtonElement): Promise<void>
{
  returnFocus = button ?? searchForm.value?.querySelector('input') ?? null
  bvid.value = id
  await nextTick()
  if (historyBody.value) { historyBody.value.scrollTop = 0 }
  historyRegion.value?.focus({ preventScroll: true })
}
async function closeVideo(): Promise<void>
{
  bvid.value = ''
  detailTab.value = 'metrics'
  await nextTick()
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
watch(() => props.streamerId, () => { page.value = undefined; bvid.value = searchText.value = titleQuery.value = ''; void load(1) }, { immediate: true })
onScopeDispose(() => controller?.abort())
watch(historyRegion, (panel, _, onCleanup) => {
  if (!panel) { dockHeight.value = 0; return }
  const measure = () => { dockHeight.value = panel.offsetHeight }
  measure()
  if (typeof ResizeObserver !== 'undefined') {
    const observer = new ResizeObserver(measure)
    observer.observe(panel)
    onCleanup(() => observer.disconnect())
  }
})
</script>

<style scoped>
.video-directory {
  --dock-edge: 16px;
}

.video-detail-dock {
  position: fixed;
  z-index: 5;
  left: calc(var(--v-layout-left, 0px) + var(--dock-edge));
  right: calc(var(--v-layout-right, 0px) + var(--dock-edge));
  bottom: calc(var(--v-layout-bottom, 0px) + env(safe-area-inset-bottom) + var(--dock-edge));
  max-width: calc(1600px - 2 * var(--dock-edge));
  margin-inline: auto;
  display: flex;
  flex-direction: column;
  max-height: min(58dvh, 40rem);
  border: 1px solid rgba(var(--v-theme-on-surface), .16);
  border-radius: 16px;
  background: rgb(var(--v-theme-surface));
  box-shadow: 0 6px 24px rgba(0, 0, 0, .2);
  overflow: hidden;
}

.video-detail-body {
  min-height: 0;
  overflow-y: auto;
  overscroll-behavior: contain;
}

@media (max-width: 600px) {
  .video-directory { --dock-edge: 8px; }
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
