<template>
  <v-card class="archive-video-card" :class="{ 'is-selected': selected }">
    <button type="button" class="archive-video-button" aria-haspopup="dialog" :aria-pressed="selected"
            :aria-labelledby="titleId" :aria-describedby="`${publishedId} ${viewsId} ${durationId}`"
            @click="emit('select', video.bvid, $event.currentTarget as HTMLButtonElement)">
      <span class="archive-video-cover">
        <img v-if="imageSource" :src="imageSource" alt="" width="320" height="180"
             loading="lazy" decoding="async" referrerpolicy="no-referrer" @error="failedCover = imageSource"/>
        <v-icon v-else icon="mdi-play-box-outline" size="36" aria-hidden="true"/>
        <span class="archive-video-views" aria-hidden="true">
          <v-icon icon="mdi-play" size="14"/>{{ views }}
        </span>
        <span :id="viewsId" class="d-sr-only">{{ t('archiveData.videoViewsValue', { value: views }) }}</span>
        <span class="archive-video-duration mono" aria-hidden="true">{{ duration }}</span>
        <span :id="durationId" class="d-sr-only">{{ t('archiveData.videoDurationValue', { value: duration }) }}</span>
      </span>
      <span class="archive-video-body">
        <span :id="titleId" class="archive-video-title" :title="video.title">{{ video.title }}</span>
        <time :id="publishedId" :datetime="video.publishedAtUtc" class="text-caption text-medium-emphasis">
          <span class="d-sr-only">{{ t('archiveData.published') }} </span>{{ formatDate(video.publishedAtUtc) }}
        </time>
      </span>
    </button>
  </v-card>
</template>

<script setup lang="ts">
import { computed, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ArchiveVideo } from '@/models/archiveSnapshots'
import { formatDate, formatDuration } from '@/utilities/format'
import { archiveMetricValue } from './archiveSnapshotPresentation'

const props = defineProps<{ video: ArchiveVideo; selected: boolean }>()
const emit = defineEmits<{ select: [bvid: string, button: HTMLButtonElement] }>()
const { t } = useI18n()
const titleId = useId()
const publishedId = useId()
const viewsId = useId()
const durationId = useId()
const failedCover = ref<string>()
const imageSource = computed(() => props.video.coverUrl && props.video.coverUrl !== failedCover.value
  ? props.video.coverUrl : undefined)
const duration = computed(() => props.video.durationSeconds == null ? '—' : formatDuration(props.video.durationSeconds * 1000))
const views = computed(() => archiveMetricValue(props.video.latestViews))
watch(() => props.video.coverUrl, () => { failedCover.value = undefined })
</script>

<style scoped>
.archive-video-card {
  height: 100%;
  overflow: hidden;
}

.archive-video-card.is-selected {
  border-color: rgb(var(--v-theme-primary));
  box-shadow: inset 0 0 0 1px rgb(var(--v-theme-primary));
}

.archive-video-button {
  display: flex;
  flex-direction: column;
  width: 100%;
  height: 100%;
  padding: 0;
  border: 0;
  color: inherit;
  background: transparent;
  font: inherit;
  text-align: start;
  cursor: pointer;
}

.archive-video-button:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: -3px;
}

.archive-video-cover {
  position: relative;
  display: grid;
  width: 100%;
  aspect-ratio: 16 / 9;
  place-items: center;
  color: rgb(var(--v-theme-on-surface-variant));
  background-color: rgb(var(--v-theme-surface-variant));
}

.archive-video-cover img {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.archive-video-duration,
.archive-video-views {
  position: absolute;
  bottom: 8px;
  padding: 2px 6px;
  border-radius: 4px;
  color: white;
  background-color: rgb(0 0 0 / 75%);
  font-size: .75rem;
}

.archive-video-views {
  inset-inline-start: 8px;
  display: inline-flex;
  align-items: center;
  gap: 2px;
}

.archive-video-duration {
  inset-inline-end: 8px;
}

.archive-video-body {
  display: grid;
  gap: 4px;
  width: 100%;
  padding: 10px var(--ui-card-padding);
}

.archive-video-title {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  overflow-wrap: anywhere;
  font-weight: 600;
}

.archive-video-button:hover .archive-video-title {
  color: rgb(var(--v-theme-primary));
}
</style>
