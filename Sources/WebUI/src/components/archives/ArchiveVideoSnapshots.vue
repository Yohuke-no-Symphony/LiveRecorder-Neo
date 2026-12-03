<template>
  <div class="form-stack">
    <ContentCard :title="t('archiveData.videos')">
      <form class="table-toolbar mb-4" @submit.prevent="openBvid">
        <v-text-field v-model="queriedBvid" :label="t('archiveData.bvid')" hide-details density="compact" required/>
        <v-btn type="submit" variant="tonal" :disabled="!validBvid">{{ t('archives.open') }}</v-btn>
      </form>
      <ContentLoadError v-if="error" :message="error" @retry="load(requestedPage)"/>
      <v-progress-linear v-if="loading" indeterminate :aria-label="t('archiveData.videos')"/>
      <p v-if="page" class="text-body-2 text-medium-emphasis mb-3">{{ archiveStatusLabel(page.status) }}</p>
      <p v-if="page?.observedAtUtc" class="text-body-2 text-medium-emphasis mb-3">{{ t('archiveData.observed') }} {{ time(page.observedAtUtc) }}</p>
      <p v-if="page && page.fromUtc !== undefined" class="text-body-2 text-medium-emphasis mb-3">
        {{ t('archiveData.directoryScope') }} {{ page.fromUtc ? time(page.fromUtc) : t('archiveData.allVideos') }}
        <span v-if="page.directoryComplete === false"> · {{ archiveStatusLabel('Partial') }}</span>
      </p>
      <ul v-if="page?.items.length" class="media-grid archive-video-grid" role="list" :aria-label="t('archiveData.videos')">
        <li v-for="video in page.items" :key="video.bvid">
          <ArchiveVideoCard :video="video" :selected="bvid === video.bvid" @select="selectVideo"/>
        </li>
      </ul>
      <p v-else-if="page && !loading && !error" class="text-body-2 text-medium-emphasis">{{ t('archiveData.empty') }}</p>
      <template v-if="page && page.total > 0" #actions>
        <span class="me-auto text-caption" aria-live="polite">{{ formatNumber(page.total) }}</span>
        <v-btn icon="mdi-chevron-left" variant="text" size="small" :aria-label="t('operationsAnalytics.previousPage')"
               :disabled="loading || page.page <= 1" @click="load(page.page - 1)"/>
        <v-btn icon="mdi-chevron-right" variant="text" size="small" :aria-label="t('operationsAnalytics.nextPage')"
               :disabled="loading || page.nextPage == null" @click="load(page.nextPage ?? page.page)"/>
      </template>
    </ContentCard>
    <section v-if="bvid" ref="historyRegion" tabindex="-1" :aria-label="t('archiveData.videoTrend', { bvid })">
      <ArchiveSnapshotHistory :key="streamerId + ':' + bvid" :streamer-id="streamerId" kind="videos" :bvid="bvid"/>
    </section>
    <p v-else class="text-body-2 text-medium-emphasis">{{ t('archiveData.selectVideo') }}</p>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import type { ArchiveVideoDirectory } from '@/models/archiveSnapshots'
import { formatDate as time, formatNumber } from '@/utilities/format'
import ArchiveSnapshotHistory from './ArchiveSnapshotHistory.vue'
import ArchiveVideoCard from './ArchiveVideoCard.vue'
import { archiveStatusLabel } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string }>()
const { t } = useI18n()
const page = shallowRef<ArchiveVideoDirectory>()
const bvid = ref('')
const queriedBvid = ref('')
const historyRegion = ref<HTMLElement>()
const validBvid = computed(() => /^BV[0-9A-Za-z]{10}$/.test(queriedBvid.value.trim()))
function openBvid(): void { if (validBvid.value) { void selectVideo(queriedBvid.value.trim()) } }
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
async function selectVideo(id: string): Promise<void>
{
  bvid.value = id
  await nextTick()
  historyRegion.value?.focus()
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
    const result = await ArchiveSnapshotsAPI.videos(props.streamerId, number, signal)
    if (!signal.aborted) { page.value = result }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}
watch(() => props.streamerId, () => { page.value = undefined; bvid.value = queriedBvid.value = ''; void load(1) }, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>

<style scoped>
.archive-video-grid {
  margin: 0;
  padding: 0;
  list-style: none;
}

.archive-video-grid > li {
  min-width: 0;
}
</style>
